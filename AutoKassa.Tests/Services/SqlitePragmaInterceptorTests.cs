using System.Diagnostics;
using AutoKassa.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class SqlitePragmaInterceptorTests : IDisposable
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"autokassa-busy-{Guid.NewGuid():N}.db");

        [Fact]
        public async Task CompetingWrite_HasFiveSecondBoundEvenWhenCancellationIsRequested()
        {
            await CreateDatabaseAsync();
            await using var locker = await LockDatabaseAsync();
            try
            {
                await using var context = CreateContext();
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                var stopwatch = Stopwatch.StartNew();

                var write = () => context.Database.ExecuteSqlRawAsync("UPDATE Categories SET IsActive = 1 WHERE Id = 1;", cts.Token);
                var exception = await write.Should().ThrowAsync<SqliteException>();

                exception.Which.SqliteErrorCode.Should().Be(5);
                stopwatch.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(4));
                stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15));
            }
            finally
            {
                await UnlockDatabaseAsync(locker);
            }
        }

        private async Task CreateDatabaseAsync()
        {
            await using var context = CreateContext();
            await context.Database.MigrateAsync();
        }

        private AppDbContext CreateContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false, DefaultTimeout = 5 }.ToString())
            .AddInterceptors(new SqlitePragmaInterceptor())
            .Options);

        private async Task<SqliteConnection> LockDatabaseAsync()
        {
            var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=false");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "BEGIN IMMEDIATE;";
            await command.ExecuteNonQueryAsync();
            return connection;
        }

        private static async Task UnlockDatabaseAsync(SqliteConnection connection)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "ROLLBACK;";
            await command.ExecuteNonQueryAsync();
        }

        public void Dispose()
        {
            foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            {
                if (File.Exists(file))
                    File.Delete(file);
            }
        }
    }
}
