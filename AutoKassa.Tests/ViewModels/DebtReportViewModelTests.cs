using System.Windows;
using System.Windows.Threading;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using AutoKassa.ViewModels.Reports;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public sealed class DebtReportViewModelTests : IDisposable
{
    private readonly TestDbContextFactory _factory;
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;

    public DebtReportViewModelTests()
    {
        (_factory, _connection) = TestDatabase.CreateWithFactory();
        _context = _factory.CreateDbContext();
    }

    [Fact]
    public void Report_GeneratesGroupsAndExportsWithoutDebtManagementCommands() => WpfTestRunner.Run(async () =>
    {
        SeedDebt(OperationType.Income, DebtStatus.Active, 100m);
        SeedDebt(OperationType.Expense, DebtStatus.Repaid, 200m);
        var export = new FakeExportService();
        var toast = new FakeToastNotificationService();
        using var vm = CreateViewModel(export, toast);

        await vm.InitializeAsync();

        vm.IsInitialized.Should().BeTrue();
        vm.HasData.Should().BeTrue();
        vm.Report!.Items.Should().HaveCount(2);
        vm.Report.ActiveReceivable.Should().Be(100m);
        vm.GroupedDebts.Should().ContainSingle();
        var firstSnapshot = vm.Report;
        vm.Invalidate();
        await vm.InitializeAsync();
        vm.Report.Should().NotBeSameAs(firstSnapshot);
        typeof(DebtReportViewModel).GetProperty("RepayDebtCommand").Should().BeNull();
        typeof(DebtReportViewModel).GetProperty("EditDebtCommand").Should().BeNull();
        typeof(DebtReportViewModel).GetProperty("DeleteDebtCommand").Should().BeNull();

        vm.ExportToPdfCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => export.LastDebtReport != null && toast.LastAction != null);
        export.LastDebtReport.Should().BeSameAs(vm.Report);
        toast.LastActionMessage.Should().Be("Отчёт PDF сохранён");
        toast.LastActionText.Should().Be("Открыть");
    });

    [Fact]
    public void ReportsTab_OpensAndRendersReadOnlyDebtReport() => WpfTestRunner.Run(async () =>
    {
        SeedDebt(OperationType.Income, DebtStatus.Active, 100m);
        var export = new FakeExportService();
        var toast = new FakeToastNotificationService();
        var report = CreateViewModel(export, toast);
        using var parent = new ReportsViewModel(new FakeDataChangeService(), new DebtOnlyReportFactory(report));
        EnsureApplication();
        var view = new AutoKassa.Views.ReportsView { DataContext = parent };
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
            parent.ShowDebtReportCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            await TestWaitHelper.WaitUntilAsync(() => report.Report != null && !report.IsLoading);
            view.UpdateLayout();

            parent.IsDebtActive.Should().BeTrue();
            parent.CurrentReport.Should().BeSameAs(report);
            report.HasData.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    });

    private DebtReportViewModel CreateViewModel(FakeExportService export, FakeToastNotificationService toast)
    {
        var settings = new SettingsService(_factory);
        var reportService = new ReportService(_factory, settings,
            new CreditCardService(_factory, new ReferenceDataCache(_factory, new DataChangeService())));
        return new DebtReportViewModel(reportService, export, new FakeDialogService(), toast, settings);
    }

    private void SeedDebt(OperationType direction, DebtStatus status, decimal amount)
    {
        var category = direction == OperationType.Income
            ? TestDatabase.SeedIncomeCategory(_context, $"Доход {status}")
            : TestDatabase.SeedExpenseCategory(_context, $"Расход {status}");
        var counterparty = TestDatabase.SeedCounterparty(_context, $"Контрагент {direction}");
        var debt = TestDatabase.SeedTransaction(_context, category.Id, amount, direction, PaymentType.Debt,
            counterpartyId: counterparty.Id, debtStatus: status);
        if (status != DebtStatus.Repaid) return;
        var payment = TestDatabase.SeedTransaction(_context, category.Id, amount, direction, PaymentType.Cash,
            counterpartyId: counterparty.Id);
        _context.DebtPayments.Add(new DebtPayment
        {
            DebtTransactionId = debt.Id,
            RepaymentTransactionId = payment.Id,
            Amount = amount
        });
        _context.SaveChanges();
    }

    private static void EnsureApplication()
    {
        var application = Application.Current;
        if (application == null)
        {
            var newApplication = new AutoKassa.App();
            newApplication.InitializeComponent();
            application = newApplication;
        }
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private sealed class DebtOnlyReportFactory : IReportViewModelFactory
    {
        private readonly DebtReportViewModel _report;
        public DebtOnlyReportFactory(DebtReportViewModel report) => _report = report;
        public BalanceReportViewModel CreateBalanceReportViewModel() => throw new NotSupportedException();
        public CategoryReportViewModel CreateCategoryReportViewModel() => throw new NotSupportedException();
        public TransactionDetailReportViewModel CreateTransactionDetailReportViewModel() => throw new NotSupportedException();
        public DebtReportViewModel CreateDebtReportViewModel() => _report;
    }
}
