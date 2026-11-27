using System.Data.Common;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace AutoKassa.Tests.Services;

public class ReferenceDataCacheTests
{
    [Theory]
    [InlineData("Categories")]
    [InlineData("Counterparties")]
    [InlineData("CreditCards")]
    public async Task Invalidate_DuringLoad_DoesNotRepublishStaleData(string section)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"autokassa-cache-{Guid.NewGuid():N}.db");
        var interceptor = new ReaderGateInterceptor(section);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={databasePath};Pooling=false")
            .AddInterceptors(interceptor)
            .Options;
        var factory = new Factory(options);

        try
        {
            await using (var setup = new AppDbContext(options))
            {
                await setup.Database.EnsureCreatedAsync();
                await setup.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                await AddProbeAsync(setup, section, "before");
                await setup.SaveChangesAsync();
            }

            var cache = new ReferenceDataCache(factory, new DataChangeService());
            var initial = await GetNamesAsync(cache, section);
            var id = initial.Single(x => x.Value == "before").Key;
            await InvalidateAsync(cache, section);

            interceptor.Arm();
            var loading = GetNamesAsync(cache, section);
            await interceptor.ReaderExecutedGate.WaitAsync(TimeSpan.FromSeconds(5));
            await using (var update = new AppDbContext(options))
            {
                await UpdateProbeAsync(update, section, id, "after");
                await update.SaveChangesAsync();
            }
            await InvalidateAsync(cache, section);
            interceptor.Release();
            await loading.WaitAsync(TimeSpan.FromSeconds(5));

            var nextRead = await GetNamesAsync(cache, section);
            nextRead[id].Should().Be("after");
        }
        finally
        {
            interceptor.Release();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    private static async Task<Dictionary<int, string>> GetNamesAsync(ReferenceDataCache cache, string section)
        => section switch
        {
            "Categories" => (await cache.GetCategoriesAsync()).ToDictionary(x => x.Id, x => x.Name),
            "Counterparties" => (await cache.GetCounterpartiesAsync()).ToDictionary(x => x.Id, x => x.Name),
            _ => (await cache.GetCreditCardsAsync()).ToDictionary(x => x.Id, x => x.Name)
        };

    private static Task InvalidateAsync(ReferenceDataCache cache, string section)
    {
        switch (section)
        {
            case "Categories": cache.InvalidateCategories(); break;
            case "Counterparties": cache.InvalidateCounterparties(); break;
            default: cache.InvalidateCreditCards(); break;
        }
        return Task.CompletedTask;
    }

    private static async Task AddProbeAsync(AppDbContext context, string section, string name)
    {
        switch (section)
        {
            case "Categories":
                context.Categories.Add(new Category { Name = name, Type = OperationType.Expense, Color = "#112233" });
                break;
            case "Counterparties":
                context.Counterparties.Add(new Counterparty { Name = name, Type = CounterpartyType.Client });
                break;
            default:
                context.CreditCards.Add(new CreditCard { Name = name });
                break;
        }
        await Task.CompletedTask;
    }

    private static async Task UpdateProbeAsync(AppDbContext context, string section, int id, string name)
    {
        switch (section)
        {
            case "Categories": (await context.Categories.SingleAsync(x => x.Id == id)).Name = name; break;
            case "Counterparties": (await context.Counterparties.SingleAsync(x => x.Id == id)).Name = name; break;
            default: (await context.CreditCards.SingleAsync(x => x.Id == id)).Name = name; break;
        }
    }

    private sealed class Factory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class ReaderGateInterceptor(string tableName) : DbCommandInterceptor
    {
        private TaskCompletionSource _readerExecuted = NewGate();
        private TaskCompletionSource _release = NewGate();
        private int _armed;

        public Task ReaderExecutedGate => _readerExecuted.Task;

        public void Arm()
        {
            _readerExecuted = NewGate();
            _release = NewGate();
            Volatile.Write(ref _armed, 1);
        }

        public void Release() => _release.TrySetResult();

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader reader,
            CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _armed) == 1 &&
                command.CommandText.Contains(tableName, StringComparison.Ordinal) &&
                Interlocked.Exchange(ref _armed, 0) == 1)
            {
                _readerExecuted.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
            }
            return reader;
        }

        private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
