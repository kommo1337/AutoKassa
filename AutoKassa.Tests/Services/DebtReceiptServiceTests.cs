using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Receipts;
using AutoKassa.Models.Reports;
using AutoKassa.Services;
using AutoKassa.Services.Receipts;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services;

public sealed class DebtReceiptServiceTests : IDisposable
{
    private readonly TestDbContextFactory _factory;
    private readonly Microsoft.Data.Sqlite.SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly DebtReceiptService _service;
    private readonly DebtService _debtService;

    public DebtReceiptServiceTests()
    {
        (_factory, _connection) = TestDatabase.CreateWithFactory();
        _context = _factory.CreateDbContext();
        _service = new DebtReceiptService(_factory);
        _debtService = new DebtService(_factory, _service);
    }

    [Theory]
    [InlineData(0, "ноль рублей 00 копеек")]
    [InlineData(1, "один рубль 00 копеек")]
    [InlineData(2.05, "два рубля 05 копеек")]
    [InlineData(5, "пять рублей 00 копеек")]
    [InlineData(1001.11, "одна тысяча один рубль 11 копеек")]
    public void RussianMoneyWords_FormatsRublesAndKopecks(decimal value, string expected)
        => RussianMoneyWords.Format(value).Should().Be(expected);

    [Fact]
    public async Task GetOrCreate_IncomeDebt_UsesCounterpartyAsDebtor()
    {
        var debt = CreateDebt(OperationType.Income);
        var document = await _service.GetOrCreateAsync(debt.Id);
        document.DebtorName.Should().Be("Иван Иванов");
        document.CreditorName.Should().Be("Автосервис «Тест»");
        document.RemainingAmount.Should().Be(1000m);
    }

    [Fact]
    public async Task PartialRepayment_UpdatesSingleReceiptWithoutCreatingZeroReceipt()
    {
        var debt = CreateDebt(OperationType.Income);
        await _service.GetOrCreateAsync(debt.Id);
        await _debtService.RepayAsync(debt.Id, 300m, PaymentType.Cash, DateTime.Today);
        var partial = await _service.GetCurrentAsync(debt.Id);
        partial!.RemainingAmount.Should().Be(700m);
        partial.PaidAmount.Should().Be(300m);
        await _debtService.RepayAsync(debt.Id, 700m, PaymentType.Cash, DateTime.Today);
        var closed = await _service.GetCurrentAsync(debt.Id);
        closed!.RemainingAmount.Should().Be(0);
        _context.DebtReceipts.Count(r => r.DebtTransactionId == debt.Id).Should().Be(1);
    }

    [Fact]
    public async Task Render_UnknownPlaceholder_ThrowsAndMissingDueDateUsesNeutralText()
    {
        var debt = CreateDebt(OperationType.Expense);
        var document = await _service.GetOrCreateAsync(debt.Id);
        document.DebtorName.Should().Be("Автосервис «Тест»");
        document.CreditorName.Should().Be("Иван Иванов");
        _service.Render(document).Should().Contain("Срок возврата сторонами не указан");
        document.Template += "{{Unknown}}";
        var action = () => _service.Render(document);
        action.Should().Throw<InvalidOperationException>().WithMessage("*Unknown*");
    }

    [Fact]
    public async Task Reopen_PreservesCustomTemplateAndPartySnapshot()
    {
        var debt = CreateDebt(OperationType.Income);
        var document = await _service.GetOrCreateAsync(debt.Id);
        document.Template = "Остаток {{RemainingAmount}}";
        document.DebtorDetails = "Пользовательские реквизиты";
        await _service.SaveAsync(document);

        var reopened = await _service.GetOrCreateAsync(debt.Id);

        reopened.Template.Should().Be("Остаток {{RemainingAmount}}");
        reopened.DebtorDetails.Should().Be("Пользовательские реквизиты");
    }

    [Fact]
    public async Task CounterpartyAndOrganizationUpdates_RefreshActiveReceiptDetailsAndPreserveTemplate()
    {
        var debt = CreateDebt(OperationType.Income);
        var document = await _service.GetOrCreateAsync(debt.Id);
        document.Template = "Должник: {{DebtorName}}\n{{DebtorDetails}}\nКредитор: {{CreditorName}}\n{{CreditorDetails}}";
        await _service.SaveAsync(document);
        var counterpartyService = new CounterpartyService(_factory,
            new ReferenceDataCache(_factory, new DataChangeService()), _service);
        var counterparty = (await counterpartyService.GetByIdAsync(debt.CounterpartyId!.Value))!;
        counterparty.FullName = "Петров Пётр Петрович";
        counterparty.Address = "г. Москва, ул. Тестовая, 1";
        counterparty.PassportSeriesNumber = "45 11 123456";
        counterparty.PassportIssuedBy = "Отделом УФМС";
        counterparty.PassportIssueDate = new DateTime(2020, 1, 15);
        counterparty.PassportDivisionCode = "123-456";
        counterparty.Representative = "Петров Пётр Петрович";

        await counterpartyService.UpdateAsync(counterparty);

        var updated = await _service.GetOrCreateAsync(debt.Id);
        updated.Template.Should().Be(document.Template);
        updated.DebtorName.Should().Be("Петров Пётр Петрович");
        updated.DebtorDetails.Should().Contain("45 11 123456")
            .And.Contain("Отделом УФМС").And.Contain("123-456").And.Contain("Тестовая");
        var persisted = await counterpartyService.GetByIdAsync(counterparty.Id);
        persisted!.PassportSeriesNumber.Should().Be("45 11 123456");
        persisted.PassportIssuedBy.Should().Be("Отделом УФМС");

        var organizationService = new OrganizationProfileService(_factory, _service);
        await organizationService.SaveAsync(new OrganizationProfile
        {
            LegalName = "ИП Сидоров",
            Inn = "770123456789",
            Ogrn = "123456789012345",
            Address = "г. Москва, ул. Организации, 2",
            City = "Москва",
            Signatory = "Сидоров С. С."
        });

        updated = await _service.GetOrCreateAsync(debt.Id);
        updated.CreditorName.Should().Be("ИП Сидоров");
        updated.CreditorDetails.Should().Contain("770123456789").And.Contain("123456789012345")
            .And.Contain("Организации").And.Contain("Сидоров С. С.");
        updated.City.Should().Be("Москва");
    }

    [Fact]
    public void DebtItem_OverdueOnlyForActiveDebtBeforeToday()
    {
        new DebtItem { Status = DebtStatus.Active, Amount = 10, DebtDueDate = DateTime.Today.AddDays(-1) }.IsOverdue.Should().BeTrue();
        new DebtItem { Status = DebtStatus.Repaid, Amount = 10, DebtDueDate = DateTime.Today.AddDays(-1) }.IsOverdue.Should().BeFalse();
        new DebtItem { Status = DebtStatus.Active, Amount = 10, DebtDueDate = DateTime.Today }.IsOverdue.Should().BeFalse();
    }

    [Fact]
    public async Task GetOrCreate_ConcurrentCalls_CreateOnlyOneReceipt()
    {
        var debt = CreateDebt(OperationType.Income);
        var otherService = new DebtReceiptService(_factory);

        var documents = await Task.WhenAll(
            _service.GetOrCreateAsync(debt.Id),
            otherService.GetOrCreateAsync(debt.Id));

        documents.Should().OnlyContain(document => document.Exists);
        (await _context.DebtReceipts.AsNoTracking().CountAsync(receipt => receipt.DebtTransactionId == debt.Id)).Should().Be(1);
    }

    [Fact]
    public async Task GetOrCreate_ActiveDebtWithZeroRemaining_DoesNotCreateReceipt()
    {
        var debt = CreateDebt(OperationType.Income);
        var payment = TestDatabase.SeedTransaction(_context, debt.CategoryId, debt.Amount, debt.Type,
            PaymentType.Cash, counterpartyId: debt.CounterpartyId);
        _context.DebtPayments.Add(new DebtPayment
        {
            DebtTransactionId = debt.Id,
            RepaymentTransactionId = payment.Id,
            Amount = debt.Amount
        });
        await _context.SaveChangesAsync();

        Func<Task> act = () => _service.GetOrCreateAsync(debt.Id);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*нулевым остатком*");
        (await _context.DebtReceipts.AsNoTracking().CountAsync(receipt => receipt.DebtTransactionId == debt.Id)).Should().Be(0);
    }

    private Transaction CreateDebt(OperationType type)
    {
        var counterparty = TestDatabase.SeedCounterparty(_context, "Контрагент");
        counterparty.FullName = "Иван Иванов";
        var category = type == OperationType.Income ? TestDatabase.SeedIncomeCategory(_context) : TestDatabase.SeedExpenseCategory(_context);
        _context.OrganizationProfiles.Single(p => p.Id == 1).LegalName = "Автосервис «Тест»";
        _context.SaveChanges();
        return TestDatabase.SeedTransaction(_context, category.Id, 1000m, type, PaymentType.Debt, counterpartyId: counterparty.Id, debtStatus: DebtStatus.Active);
    }

    public void Dispose() { _context.Dispose(); _connection.Dispose(); }
}
