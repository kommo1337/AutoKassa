using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.ViewModels
{
    /// <summary>
    /// Регрессионные тесты на «фантомные операции»: операция с будущей датой
    /// раньше сохранялась молча и «появлялась из ниоткуда» в свой день.
    /// Теперь сохранение требует подтверждения через диалог.
    /// </summary>
    public class TransactionEditViewModelTests : IDisposable
    {
        private readonly TestDbContextFactory _factory;
        private readonly Microsoft.Data.Sqlite.SqliteConnection _conn;
        private readonly AppDbContext _ctx;
        private readonly FakeDialogService _dialogService;
        private readonly FakeToastNotificationService _toastService;
        private readonly Category _category;

        public TransactionEditViewModelTests()
        {
            (_factory, _conn) = TestDatabase.CreateWithFactory();
            _ctx = _factory.CreateDbContext();
            _dialogService = new FakeDialogService();
            _toastService = new FakeToastNotificationService();
            _category = TestDatabase.SeedExpenseCategory(_ctx);
        }

        public void Dispose()
        {
            _ctx.Dispose();
            _conn.Dispose();
        }

        private TransactionEditViewModel CreateViewModel(Action<AppSettings>? configureSettings = null, IDataChangeService? dataChangeService = null)
        {
            var cache = new ReferenceDataCache(_factory, dataChangeService ?? new DataChangeService());
            var settingsService = new SettingsService(_factory);
            if (configureSettings != null)
                configureSettings(settingsService.GetSettings());
            return new TransactionEditViewModel(
                new TransactionService(_factory),
                new CategoryService(_factory, cache),
                new CreditCardService(_factory, cache),
                new CounterpartyService(_factory, cache, new FakeDebtReceiptService()),
                _dialogService,
                settingsService,
                _toastService,
                dataChangeService);
        }

        private async Task<TransactionEditViewModel> CreateInitializedViewModelAsync()
        {
            var vm = CreateViewModel();
            await TestWaitHelper.WaitUntilAsync(() => vm.Categories.Count > 0);

            vm.Type = OperationType.Expense;
            vm.AmountText = "100";
            vm.SelectedCategory = _category;
            return vm;
        }

        [Fact]
        public void InitializeForAdd_UsesConfiguredOperationAndPaymentTypes()
        {
            var vm = CreateViewModel(settings =>
            {
                settings.DefaultOperationType = (int)OperationType.Income;
                settings.DefaultPaymentType = (int)PaymentType.NonCash;
            });

            vm.InitializeForAdd();

            vm.Type.Should().Be(OperationType.Income);
            vm.SelectedPaymentType.Should().Be(PaymentType.NonCash);
        }

        [Fact]
        public async Task SaveAsync_FutureDate_ConfirmationDeclined_DoesNotSave()
        {
            var vm = await CreateInitializedViewModelAsync();
            vm.Date = DateTime.Today.AddDays(5);
            _dialogService.ConfirmationResult = false;

            vm.SaveCommand.Execute(null);
            await TestWaitHelper.WaitUntilAsync(() => _dialogService.LastConfirmation != null);
            await Task.Delay(300); // даём время ошибочно продолжить сохранение

            vm.SavedTransaction.Should().BeNull();
            (await _ctx.Transactions.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task SaveAsync_FutureDate_ConfirmationAccepted_Saves()
        {
            var vm = await CreateInitializedViewModelAsync();
            var futureDate = DateTime.Today.AddDays(5);
            vm.Date = futureDate;
            _dialogService.ConfirmationResult = true;

            vm.SaveCommand.Execute(null);
            await TestWaitHelper.WaitUntilAsync(() => vm.SavedTransaction != null);

            _dialogService.LastConfirmation.Should().NotBeNull();
            var saved = await _ctx.Transactions.SingleAsync();
            saved.Date.Should().Be(futureDate);
            saved.Amount.Should().Be(100m);
        }

        [Fact]
        public async Task SaveAsync_Today_SavesWithoutConfirmation()
        {
            var vm = await CreateInitializedViewModelAsync();
            vm.Date = DateTime.Today;

            vm.SaveCommand.Execute(null);
            await TestWaitHelper.WaitUntilAsync(() => vm.SavedTransaction != null);

            _dialogService.LastConfirmation.Should().BeNull();
            (await _ctx.Transactions.CountAsync()).Should().Be(1);
        }
        [Fact]
        public async Task InitializeForEdit_InactiveOriginalReferences_RemainSelected()
        {
            var counterparty = TestDatabase.SeedCounterparty(_ctx, "Исторический");
            var transaction = TestDatabase.SeedTransaction(
                _ctx,
                _category.Id,
                100m,
                OperationType.Expense,
                PaymentType.Debt,
                counterpartyId: counterparty.Id,
                debtStatus: DebtStatus.Active);
            _category.IsActive = false;
            counterparty.IsActive = false;
            await _ctx.SaveChangesAsync();
            using var vm = CreateViewModel();

            vm.InitializeForEdit(transaction);
            await TestWaitHelper.WaitUntilAsync(() => vm.SelectedCounterparty != null && vm.SelectedCategory?.Id == _category.Id);

            vm.SelectedCategory!.IsActive.Should().BeFalse();
            vm.SelectedCounterparty!.IsActive.Should().BeFalse();
        }

        [Fact]
        public async Task DataChanged_DeactivatedCounterparty_ClearsSelectionInsteadOfSavingStaleValue()
        {
            var dataChangeService = new DataChangeService();
            using var vm = CreateViewModel(dataChangeService: dataChangeService);
            await TestWaitHelper.WaitUntilAsync(() => vm.Categories.Count > 0);
            var counterparty = TestDatabase.SeedCounterparty(_ctx, "Открытый редактор");
            dataChangeService.NotifyDataChanged();
            await TestWaitHelper.WaitUntilAsync(() => vm.AvailableCounterparties.Any(c => c.Id == counterparty.Id));
            vm.SelectedPaymentType = PaymentType.Debt;
            vm.SelectedCounterparty = vm.AvailableCounterparties.Single(c => c.Id == counterparty.Id);
            counterparty.IsActive = false;
            await _ctx.SaveChangesAsync();

            dataChangeService.NotifyDataChanged();
            await TestWaitHelper.WaitUntilAsync(() => vm.SelectedCounterparty == null);

            vm.HasErrors.Should().BeTrue();
        }
    }
}
