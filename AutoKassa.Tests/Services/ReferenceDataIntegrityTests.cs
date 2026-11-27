using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services;

public class ReferenceDataIntegrityTests : IDisposable
{
    private readonly TestDbContextFactory _factory;
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly ReferenceDataCache _cache;
    private readonly CategoryService _categories;
    private readonly CounterpartyService _counterparties;

    public ReferenceDataIntegrityTests()
    {
        (_factory, _connection) = TestDatabase.CreateWithFactory();
        _context = _factory.CreateDbContext();
        _cache = new ReferenceDataCache(_factory, new DataChangeService());
        _categories = new CategoryService(_factory, _cache);
        _counterparties = new CounterpartyService(_factory, _cache, new FakeDebtReceiptService());
    }

    [Fact]
    public async Task SystemCategory_DeleteAndProtectedUpdates_AreRejected()
    {
        var system = await _context.Categories.AsNoTracking().SingleAsync(c => c.Id == 11);
        var originalName = system.Name;

        (await FluentActions.Awaiting(() => _categories.DeleteAsync(system.Id)).Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*системную*");

        system.Name = "Переименовано";
        await FluentActions.Awaiting(() => _categories.UpdateAsync(system)).Should().ThrowAsync<InvalidOperationException>();
        system.Name = originalName;
        system.Type = OperationType.Income;
        await FluentActions.Awaiting(() => _categories.UpdateAsync(system)).Should().ThrowAsync<InvalidOperationException>();
        system.Type = OperationType.Expense;
        system.IsSystem = false;
        await FluentActions.Awaiting(() => _categories.UpdateAsync(system)).Should().ThrowAsync<InvalidOperationException>();

        var stored = await _context.Categories.AsNoTracking().SingleAsync(c => c.Id == 11);
        stored.Name.Should().Be(originalName);
        stored.Type.Should().Be(OperationType.Expense);
        stored.IsSystem.Should().BeTrue();
    }

    [Fact]
    public async Task CategoryType_WithHistory_CannotChange()
    {
        var category = TestDatabase.SeedExpenseCategory(_context, "История");
        TestDatabase.SeedTransaction(_context, category.Id, 100m);
        category.Type = OperationType.Income;

        await FluentActions.Awaiting(() => _categories.UpdateAsync(category)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    public async Task CategoryColor_InvalidValue_IsRejected(string? color)
    {
        var action = () => _categories.AddAsync(new Category
        {
            Name = $"Цвет-{color ?? "null"}",
            Type = OperationType.Expense,
            Color = color!
        });

        await FluentActions.Awaiting(action).Should().ThrowAsync<ArgumentException>().WithMessage("*#RRGGBB*");
    }

    [Fact]
    public async Task CategoryNames_AreTrimmedBeforeValidationAndUniquenessCheck()
    {
        var created = await _categories.AddAsync(new Category
        {
            Name = "  Поставки  ",
            Type = OperationType.Expense,
            Color = "#112233"
        });
        created.Name.Should().Be("Поставки");

        var duplicate = () => _categories.AddAsync(new Category
        {
            Name = " ПОСТАВКИ ",
            Type = OperationType.Expense,
            Color = "#112233"
        });
        await FluentActions.Awaiting(duplicate).Should().ThrowAsync<InvalidOperationException>();

        var boundary = await _categories.AddAsync(new Category
        {
            Name = $"  {new string('я', 100)}  ",
            Type = OperationType.Expense,
            Color = "#112233"
        });
        boundary.Name.Should().HaveLength(100);
    }

    [Fact]
    public async Task ConcurrentCategoryAdds_WithUnicodeCaseDifference_CreateOnlyOneRow()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => TryAddCategoryAsync(i % 2 == 0 ? "Гонка" : "ГОНКА")));

        results.Count(x => x).Should().Be(1);
        (await _context.Categories.CountAsync(c => c.Name == "Гонка" || c.Name == "ГОНКА")).Should().Be(1);
    }

    [Fact]
    public async Task DefaultCategory_CannotBeDeactivatedDirectlyOrThroughUpdate()
    {
        var category = TestDatabase.SeedExpenseCategory(_context, "По умолчанию");
        var settings = await _context.AppSettings.SingleAsync();
        settings.DefaultExpenseCategoryId = category.Id;
        await _context.SaveChangesAsync();

        await FluentActions.Awaiting(() => _categories.DeactivateAsync(category.Id)).Should().ThrowAsync<InvalidOperationException>();
        category.IsActive = false;
        await FluentActions.Awaiting(() => _categories.UpdateAsync(category)).Should().ThrowAsync<InvalidOperationException>();
        (await _context.Categories.AsNoTracking().SingleAsync(c => c.Id == category.Id)).IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task CounterpartyUpdate_UnicodeDuplicateOtherId_IsRejectedButSameIdIsAllowed()
    {
        var first = await _counterparties.AddAsync(new Counterparty { Name = "Первый", Type = CounterpartyType.Client });
        await _counterparties.AddAsync(new Counterparty { Name = "Поставщик", Type = CounterpartyType.Supplier });
        first.Name = "ПОСТАВЩИК";

        await FluentActions.Awaiting(() => _counterparties.UpdateAsync(first)).Should().ThrowAsync<InvalidOperationException>();

        first.Name = "ПЕРВЫЙ";
        await FluentActions.Awaiting(() => _counterparties.UpdateAsync(first)).Should().NotThrowAsync();
    }

    [Fact]
    public async Task CounterpartyNames_AreTrimmedAndConcurrentUnicodeDuplicatesAreRejected()
    {
        var created = await _counterparties.AddAsync(new Counterparty { Name = "  Клиент  ", Type = CounterpartyType.Client });
        created.Name.Should().Be("Клиент");
        await FluentActions.Awaiting(() => _counterparties.AddAsync(new Counterparty { Name = " КЛИЕНТ ", Type = CounterpartyType.Client }))
            .Should().ThrowAsync<InvalidOperationException>();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => TryAddCounterpartyAsync(i % 2 == 0 ? "Гонка" : "ГОНКА")));
        results.Count(x => x).Should().Be(1);
        (await _context.Counterparties.CountAsync(c => c.Name == "Гонка" || c.Name == "ГОНКА")).Should().Be(1);
    }

    [Fact]
    public async Task CounterpartyUpdate_StaleVersion_IsRejected()
    {
        var created = await _counterparties.AddAsync(new Counterparty { Name = "Версия", Type = CounterpartyType.Client });
        var stale = new Counterparty { Id = created.Id, Version = created.Version, Name = "Старый редактор", Type = CounterpartyType.Client };
        created.Name = "Новый редактор";
        await _counterparties.UpdateAsync(created);

        await FluentActions.Awaiting(() => _counterparties.UpdateAsync(stale))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*другом открытом редакторе*");
    }

    [Fact]
    public async Task DebtAddAndUpdate_InactiveCounterparty_AreRejected()
    {
        var category = TestDatabase.SeedIncomeCategory(_context, "Долг");
        var counterparty = TestDatabase.SeedCounterparty(_context, "Неактивный");
        counterparty.IsActive = false;
        await _context.SaveChangesAsync();
        var service = new TransactionService(_factory);
        var transaction = new Transaction
        {
            Date = DateTime.Today,
            Amount = 100m,
            Type = OperationType.Income,
            CategoryId = category.Id,
            PaymentType = PaymentType.Debt,
            CounterpartyId = counterparty.Id
        };

        await FluentActions.Awaiting(() => service.AddAsync(transaction)).Should().ThrowAsync<InvalidOperationException>();

        counterparty.IsActive = true;
        await _context.SaveChangesAsync();
        await service.AddAsync(transaction);
        counterparty.IsActive = false;
        await _context.SaveChangesAsync();
        transaction.Amount = 120m;
        await service.UpdateAsync(transaction);

        var other = TestDatabase.SeedCounterparty(_context, "Другой неактивный");
        other.IsActive = false;
        await _context.SaveChangesAsync();
        transaction.CounterpartyId = other.Id;
        await FluentActions.Awaiting(() => service.UpdateAsync(transaction)).Should().ThrowAsync<InvalidOperationException>();
    }

    private async Task<bool> TryAddCategoryAsync(string name)
    {
        try
        {
            await _categories.AddAsync(new Category { Name = name, Type = OperationType.Expense, Color = "#112233" });
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<bool> TryAddCounterpartyAsync(string name)
    {
        try
        {
            await _counterparties.AddAsync(new Counterparty { Name = name, Type = CounterpartyType.Client });
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }
}
