using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Services.Debts;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using AutoKassa.Views;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public sealed class DebtsViewModelTests : IDisposable
{
    private readonly TestDbContextFactory _factory;
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly Category _incomeCategory;
    private readonly Category _expenseCategory;
    private readonly FakeDialogService _dialog = new();
    private readonly FakeToastNotificationService _toast = new();
    private readonly FakeDataChangeService _dataChange = new();
    private FaultableDebtService _debtService = null!;
    private FakeExportService _exportService = null!;

    public DebtsViewModelTests()
    {
        (_factory, _connection) = TestDatabase.CreateWithFactory();
        _context = _factory.CreateDbContext();
        _incomeCategory = TestDatabase.SeedIncomeCategory(_context, "Долги-доходы");
        _expenseCategory = TestDatabase.SeedExpenseCategory(_context, "Долги-расходы");
        _dialog.ConfirmationResult = true;
    }

    [Fact]
    public void Defaults_AreActiveAndDueDate() => WpfTestRunner.Run(() =>
    {
        using var vm = CreateViewModel();
        vm.StatusFilter.Should().Be("Active");
        vm.SortByDueDate.Should().BeTrue();
        vm.HasFilters.Should().BeFalse();
        return Task.CompletedTask;
    });

    [Fact]
    public void DueDateSort_PutsOverdueNearestAndNoDateFirstInThatOrder() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("Сроки");
        var overdue = SeedDebt(counterparty.Id, 100, dueDate: DateTime.Today.AddDays(-2), date: DateTime.Today.AddDays(-10));
        var nearest = SeedDebt(counterparty.Id, 200, dueDate: DateTime.Today.AddDays(1), date: DateTime.Today.AddDays(-9));
        var later = SeedDebt(counterparty.Id, 300, dueDate: DateTime.Today.AddDays(10), date: DateTime.Today.AddDays(-8));
        var noDate = SeedDebt(counterparty.Id, 400, dueDate: null, date: DateTime.Today.AddDays(-7));
        using var vm = CreateViewModel();
        await LoadAsync(vm);

        vm.FilteredDebts.Select(item => item.Id).Should().ContainInOrder(overdue.Id, nearest.Id, later.Id, noDate.Id);
    });

    [Fact]
    public void GlobalAndCounterpartySummaries_DoNotDependOnVisibleFilters() => WpfTestRunner.Run(async () =>
    {
        var first = SeedCounterparty("Первый");
        var second = SeedCounterparty("Второй");
        SeedDebt(first.Id, 22_000);
        SeedDebt(first.Id, 150_000, repaid: 90_000);
        SeedDebt(second.Id, 5_000, direction: OperationType.Expense);
        using var vm = CreateViewModel();
        await LoadAsync(vm);

        vm.GlobalReceivable.Should().Be(82_000);
        vm.GlobalPayable.Should().Be(5_000);
        vm.GlobalActiveDebtCount.Should().Be(3);
        vm.GlobalActiveRemaining.Should().Be(87_000);

        vm.SelectedCounterparty = vm.AllCounterparties.Single(item => item.Id == first.Id);
        vm.SelectedCounterpartyReceivable.Should().Be(82_000);
        vm.SelectedCounterpartyPayable.Should().Be(0);
        vm.SelectedCounterpartyActiveDebtCount.Should().Be(2);

        vm.Direction = OperationType.Expense;
        vm.StatusFilter = "Repaid";
        vm.DateFrom = DateTime.Today.AddYears(10);
        vm.GlobalReceivable.Should().Be(82_000);
        vm.GlobalPayable.Should().Be(5_000);
        vm.SelectedCounterpartyReceivable.Should().Be(82_000);
        vm.FilteredDebts.Should().BeEmpty();
    });

    [Fact]
    public void StatusCounts_UseOtherFiltersButNotCurrentStatus() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("Статусы");
        SeedDebt(counterparty.Id, 100);
        SeedDebt(counterparty.Id, 200, dueDate: DateTime.Today.AddDays(-1));
        SeedDebt(counterparty.Id, 300, repaid: 300, status: DebtStatus.Repaid);
        SeedDebt(counterparty.Id, 400, status: DebtStatus.WrittenOff);
        SeedDebt(counterparty.Id, 500, direction: OperationType.Expense);
        using var vm = CreateViewModel();
        await LoadAsync(vm);

        vm.StatusFilter = "Overdue";
        vm.AllStatusCount.Should().Be(5);
        vm.ActiveStatusCount.Should().Be(3);
        vm.OverdueStatusCount.Should().Be(1);
        vm.RepaidStatusCount.Should().Be(1);
        vm.WrittenOffStatusCount.Should().Be(1);

        vm.Direction = OperationType.Income;
        vm.AllStatusCount.Should().Be(4);
        vm.ActiveStatusCount.Should().Be(2);
        vm.OverdueStatusCount.Should().Be(1);
        vm.RepaidStatusCount.Should().Be(1);
        vm.WrittenOffStatusCount.Should().Be(1);
    });

    [Fact]
    public void ResetFilters_IsSynchronousRestoresDefaultsAndKeepsCounterparty() => WpfTestRunner.Run(async () =>
    {
        var first = SeedCounterparty("Первый");
        var second = SeedCounterparty("Второй");
        SeedDebt(first.Id, 100);
        SeedDebt(second.Id, 200);
        using var vm = CreateViewModel();
        await LoadAsync(vm);
        vm.SelectedCounterparty = vm.AllCounterparties.Single(item => item.Id == second.Id);
        vm.StatusFilter = "All";
        vm.Direction = OperationType.Expense;
        vm.SortByDueDate = false;
        vm.DateFrom = DateTime.Today.AddMonths(-2);
        vm.DateTo = DateTime.Today;

        vm.ResetFiltersCommand.Execute(null);

        vm.StatusFilter.Should().Be("Active");
        vm.Direction.Should().BeNull();
        vm.SortByDueDate.Should().BeTrue();
        vm.DateFrom.Should().BeNull();
        vm.DateTo.Should().BeNull();
        vm.DebtSearch.Should().BeEmpty();
        vm.PeriodLabel.Should().Be("За всё время");
        vm.SelectedCounterparty!.Id.Should().Be(second.Id);
        vm.HasFilters.Should().BeFalse();
    });

    [Fact]
    public void FilteringAndReload_PreserveExpandedItemInstanceAndReloadHistory() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("История");
        var debt = SeedDebt(counterparty.Id, 150_000, repaid: 90_000);
        using var vm = CreateViewModel();
        await LoadAsync(vm);
        var original = vm.FilteredDebts.Single(item => item.Id == debt.Id);
        original.IsExpanded = true;
        await TestWaitHelper.WaitUntilAsync(() => original.PaymentsLoaded);
        original.Payments.Should().ContainSingle(payment => payment.Amount == 90_000);

        vm.StatusFilter = "Repaid";
        vm.FilteredDebts.Should().NotContain(original);
        vm.StatusFilter = "Active";
        vm.FilteredDebts.Single(item => item.Id == debt.Id).Should().BeSameAs(original);
        original.IsExpanded.Should().BeTrue();

        var callsBeforeReload = _debtService.GetPaymentsCallCount;
        vm.RefreshCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => !vm.IsLoading && _debtService.GetPaymentsCallCount > callsBeforeReload);

        vm.FilteredDebts.Single(item => item.Id == debt.Id).Should().BeSameAs(original);
        original.IsExpanded.Should().BeTrue();
        original.PaymentsLoaded.Should().BeTrue();
    });

    [Fact]
    public void Export_UsesExactlyVisibleDebtIds() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("Экспорт");
        var visible = SeedDebt(counterparty.Id, 100, direction: OperationType.Income);
        SeedDebt(counterparty.Id, 200, direction: OperationType.Expense);
        SeedDebt(counterparty.Id, 300, repaid: 300, status: DebtStatus.Repaid, direction: OperationType.Income);
        using var vm = CreateViewModel();
        await LoadAsync(vm);
        vm.Direction = OperationType.Income;

        vm.ExportPdfCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => _exportService.LastDebtReport != null);

        _exportService.LastDebtReport!.Items.Select(item => item.TransactionId).Should().Equal(visible.Id);
        vm.FilteredDebts.Select(item => item.Id).Should().Equal(visible.Id);
        _toast.LastActionMessage.Should().Be("Список долгов PDF сохранён");
        _toast.LastActionText.Should().Be("Открыть");
        _toast.LastAction.Should().NotBeNull();
    });

    [Fact]
    public void LoadError_IsVisibleAndCanBeRetried() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("Ошибка");
        SeedDebt(counterparty.Id, 100);
        using var vm = CreateViewModel();
        _debtService.GetDebtsException = new IOException("database failed");
        await LoadAsync(vm);

        vm.HasLoadError.Should().BeTrue();
        vm.ShowEmptyState.Should().BeFalse();
        vm.LoadError.Should().Contain("Не удалось загрузить долги").And.NotContain("database failed");

        _debtService.GetDebtsException = null;
        vm.RefreshCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => !vm.IsLoading && vm.HasDebts);
        vm.HasLoadError.Should().BeFalse();
    });

    [Fact]
    public void ExportError_IsShownToUser() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("Ошибка экспорта");
        SeedDebt(counterparty.Id, 100);
        using var vm = CreateViewModel();
        await LoadAsync(vm);
        _exportService.DebtExportException = new IOException("disk failed");

        vm.ExportPdfCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => vm.HasExportError);

        vm.ExportError.Should().Contain("Не удалось экспортировать").And.NotContain("disk failed");
        _toast.LastError.Should().Be("Не удалось экспортировать список долгов");
    });

    [Fact]
    public void RepayAndWriteOffAvailability_RespectStatusAndPayments() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("Действия");
        var plain = SeedDebt(counterparty.Id, 100);
        var partial = SeedDebt(counterparty.Id, 200, repaid: 50);
        var repaid = SeedDebt(counterparty.Id, 300, repaid: 300, status: DebtStatus.Repaid);
        using var vm = CreateViewModel();
        await LoadAsync(vm);

        var plainItem = vm.FilteredDebts.Single(item => item.Id == plain.Id);
        var partialItem = vm.FilteredDebts.Single(item => item.Id == partial.Id);
        plainItem.CanRepay.Should().BeTrue();
        plainItem.CanWriteOff.Should().BeTrue();
        partialItem.CanRepay.Should().BeTrue();
        partialItem.CanWriteOff.Should().BeFalse();
        partialItem.WriteOffToolTip.Should().Be("Сначала удалите погашения");
        vm.WriteOffDebtCommand.CanExecute(partialItem).Should().BeFalse();

        vm.StatusFilter = "Repaid";
        var repaidItem = vm.FilteredDebts.Single(item => item.Id == repaid.Id);
        repaidItem.CanRepay.Should().BeFalse();
        repaidItem.CanWriteOff.Should().BeFalse();
    });

    [Fact]
    public void View_PartiallyRepaidDebt_RendersProgressWithOneWayBinding() => WpfTestRunner.Run(async () =>
    {
        var counterparty = SeedCounterparty("Реальная разметка");
        SeedDebt(counterparty.Id, 200, repaid: 50);
        using var vm = CreateViewModel();
        await LoadAsync(vm);
        var application = Application.Current;
        if (application == null)
        {
            var newApplication = new AutoKassa.App();
            newApplication.InitializeComponent();
            application = newApplication;
        }
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var view = new DebtsView { DataContext = vm };
        var window = new Window
        {
            Width = 1400,
            Height = 900,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Content = view
        };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            view.UpdateLayout();

            var binding = FindVisualChildren<ProgressBar>(view)
                .Select(progress => BindingOperations.GetBinding(progress, RangeBase.ValueProperty))
                .FirstOrDefault(candidate => candidate?.Path.Path == nameof(DebtListItemViewModel.Progress));
            binding.Should().NotBeNull();
            binding!.Mode.Should().Be(BindingMode.OneWay);
            var menuButton = FindVisualChildren<Button>(view)
                .First(button => button.ToolTip as string == "Действия с контрагентом");
            menuButton.ContextMenu.Style.Should().BeSameAs(view.Resources["CounterpartyContextMenuStyle"]);
            ((MenuItem)menuButton.ContextMenu.Items[0]).Style.Should().BeSameAs(view.Resources["CounterpartyMenuItemStyle"]);
            ((MenuItem)menuButton.ContextMenu.Items[1]).Style.Should().BeSameAs(view.Resources["CounterpartyMenuItemStyle"]);
            menuButton.ContextMenu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.Render);
            menuButton.ContextMenu.IsOpen.Should().BeTrue();
            menuButton.ContextMenu.IsOpen = false;
        }
        finally
        {
            window.Close();
        }

        static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is T match) yield return match;
                foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
            }
        }
    });

    private DebtsViewModel CreateViewModel()
    {
        var cache = new ReferenceDataCache(_factory, new DataChangeService());
        var counterpartyService = new CounterpartyService(_factory, cache, new FakeDebtReceiptService());
        var categoryService = new CategoryService(_factory, cache);
        var transactionService = new TransactionService(_factory);
        var creditCardService = new CreditCardService(_factory, cache);
        var reportService = new ReportService(_factory, new SettingsService(_factory), creditCardService);
        _debtService = new FaultableDebtService(new DebtService(_factory));
        _exportService = new FakeExportService();
        var receiptService = new FakeDebtReceiptService();
        var receiptExport = new FakeDebtReceiptExportService();
        var receiptPrint = new FakeDebtReceiptPrintService();
        return new DebtsViewModel(
            _debtService,
            transactionService,
            counterpartyService,
            reportService,
            _exportService,
            _dialog,
            _toast,
            _dataChange,
            new DebtEditViewModelFactory(transactionService, categoryService, counterpartyService, _dialog, _toast),
            new FakeDebtReceiptViewModelFactory(receiptService, receiptExport, receiptPrint, _dialog, _toast),
            receiptService,
            receiptPrint,
            receiptExport);
    }

    private async Task LoadAsync(DebtsViewModel vm)
    {
        vm.OnNavigatedTo();
        await TestWaitHelper.WaitUntilAsync(() => _debtService.GetDebtsCallCount > 0 && !vm.IsLoading);
    }

    private Counterparty SeedCounterparty(string name) => TestDatabase.SeedCounterparty(_context, name);

    private Transaction SeedDebt(int counterpartyId, decimal amount, decimal repaid = 0,
        DebtStatus status = DebtStatus.Active, OperationType direction = OperationType.Income,
        DateTime? dueDate = null, DateTime? date = null)
    {
        var category = direction == OperationType.Income ? _incomeCategory : _expenseCategory;
        var debt = TestDatabase.SeedTransaction(_context, category.Id, amount, direction, PaymentType.Debt,
            date: date ?? DateTime.Today, counterpartyId: counterpartyId, debtStatus: status);
        debt.DebtDueDate = dueDate;
        if (repaid > 0)
        {
            var payment = TestDatabase.SeedTransaction(_context, category.Id, repaid, direction, PaymentType.Cash,
                date: date ?? DateTime.Today, counterpartyId: counterpartyId);
            _context.DebtPayments.Add(new DebtPayment
            {
                DebtTransactionId = debt.Id,
                RepaymentTransactionId = payment.Id,
                Amount = repaid
            });
        }
        _context.SaveChanges();
        return debt;
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }
}
