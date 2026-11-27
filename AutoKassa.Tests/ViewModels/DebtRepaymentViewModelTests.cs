using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public sealed class DebtRepaymentViewModelTests : IDisposable
{
    private readonly TestDbContextFactory _factory;
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly DebtService _debtService;
    private readonly FakeDialogService _dialog = new();
    private readonly FakeToastNotificationService _toast = new();
    private readonly FakeDataChangeService _dataChange = new();
    private readonly int _categoryId;
    private readonly int _counterpartyId;

    public DebtRepaymentViewModelTests()
    {
        (_factory, _connection) = TestDatabase.CreateWithFactory();
        _context = _factory.CreateDbContext();
        _debtService = new DebtService(_factory);
        _categoryId = TestDatabase.SeedIncomeCategory(_context, "Погашения").Id;
        _counterpartyId = TestDatabase.SeedCounterparty(_context, "Должник").Id;
    }

    [Fact]
    public async Task Initialize_UsesFullRemainingAndShowsItOnButton()
    {
        var debt = await CreateDebtItem(150_000, 90_000);
        using var vm = CreateViewModel(debt);

        vm.Amount.Should().Be(60_000);
        vm.Debt.RemainingAmount.Should().Be(60_000);
        vm.RemainingAfterPayment.Should().Be(0);
        vm.RepayButtonText.Should().Contain("Погасить").And.Contain("60");
        vm.HasUnsavedChanges.Should().BeFalse();
    }

    [Fact]
    public async Task PartialAmount_RecalculatesRemainingAfterPayment()
    {
        var debt = await CreateDebtItem(150_000, 90_000);
        using var vm = CreateViewModel(debt);

        vm.AmountText = "20 000";

        vm.Amount.Should().Be(20_000);
        vm.RemainingAfterPayment.Should().Be(40_000);
        vm.RemainingAfterPaymentText.Should().Contain("40");
        vm.HasUnsavedChanges.Should().BeTrue();
    }

    [Fact]
    public async Task ZeroExcessFutureDateAndLongDescription_AreValidatedInline()
    {
        var debt = await CreateDebtItem(150_000, 90_000);
        using var vm = CreateViewModel(debt);

        vm.AmountText = "0";
        vm.AmountError.Should().Contain("больше 0");
        vm.AmountText = "60001";
        vm.AmountError.Should().Contain("не может превышать остаток");
        vm.Date = DateTime.Now.AddDays(1);
        vm.DateError.Should().Contain("не может быть в будущем");
        vm.Description = new string('x', 501);
        vm.DescriptionError.Should().Contain("500");

        vm.RepayCommand.CanExecute(null).Should().BeFalse();
        vm.RepayCommand.Execute(null);
        (await _context.DebtPayments.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Save_NotifiesOnceAndAwaitsOnSaved()
    {
        var debt = await CreateDebtItem(100_000);
        using var vm = CreateViewModel(debt);
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackCompleted = false;
        vm.OnSaved = async () =>
        {
            callbackStarted.TrySetResult();
            await releaseCallback.Task;
            callbackCompleted = true;
        };

        vm.RepayCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => callbackStarted.Task.IsCompleted);

        vm.SavedTransaction.Should().NotBeNull();
        _dataChange.NotificationCount.Should().Be(1);
        vm.IsSaving.Should().BeTrue();
        callbackCompleted.Should().BeFalse();

        releaseCallback.SetResult();
        await TestWaitHelper.WaitUntilAsync(() => callbackCompleted && !vm.IsSaving);
        _dataChange.NotificationCount.Should().Be(1);
        await using var verification = _factory.CreateDbContext();
        (await verification.DebtPayments.CountAsync()).Should().Be(1);
        (await verification.Transactions.SingleAsync(item => item.Id == debt.TransactionId)).DebtStatus.Should().Be(DebtStatus.Repaid);
    }

    [Fact]
    public async Task DirtyCancel_RequiresConfirmation()
    {
        var debt = await CreateDebtItem(100_000);
        using var vm = CreateViewModel(debt);
        var cancelled = false;
        vm.OnCancelled = () => cancelled = true;
        vm.AmountText = "50";
        _dialog.ConfirmationResult = false;

        vm.CancelCommand.Execute(null);
        cancelled.Should().BeFalse();
        _dialog.LastConfirmation.Should().Contain("несохранённые изменения");

        _dialog.ConfirmationResult = true;
        vm.CancelCommand.Execute(null);
        cancelled.Should().BeTrue();
        vm.SavedTransaction.Should().BeNull();
    }

    [Fact]
    public async Task TechnicalError_ShowsFriendlyMessage()
    {
        var debt = await CreateDebtItem(100_000);
        using var vm = CreateViewModel(debt);
        _connection.Close();

        vm.RepayCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => _dialog.LastError != null);

        _dialog.LastError.Should().Contain("Не удалось создать погашение").And.NotContain("SQLite");
    }

    private DebtRepaymentViewModel CreateViewModel(DebtItem debt)
    {
        var vm = new DebtRepaymentViewModel(_debtService, _dialog, _toast, _dataChange);
        vm.Initialize(debt);
        return vm;
    }

    private async Task<DebtItem> CreateDebtItem(decimal amount, decimal paid = 0)
    {
        var debt = TestDatabase.SeedTransaction(_context, _categoryId, amount, OperationType.Income,
            PaymentType.Debt, counterpartyId: _counterpartyId, debtStatus: DebtStatus.Active);
        if (paid > 0) await _debtService.RepayAsync(debt.Id, paid, PaymentType.Cash, DateTime.Today);
        return (await _debtService.GetDebtsAsync()).Single(item => item.TransactionId == debt.Id);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }
}
