using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Services;
using AutoKassa.ViewModels.Reports;

namespace AutoKassa.ViewModels;

public sealed class ReportsViewModel : ViewModelBase, INavigationAware, IPageViewModel
{
    private readonly IDataChangeService _dataChangeService;
    private readonly IReportViewModelFactory _reportFactory;
    private BaseReportViewModel? _currentReport;
    private bool _isInitialized;

    public ReportsViewModel(IDataChangeService dataChangeService, IReportViewModelFactory reportFactory)
    {
        _dataChangeService = dataChangeService; _reportFactory = reportFactory;
        ShowBalanceReportCommand = new RelayCommand(_ => ShowBalanceReport());
        ShowCategoryReportCommand = new RelayCommand(_ => ShowCategoryReport());
        ShowTransactionDetailReportCommand = new RelayCommand(_ => ShowTransactionDetailReport());
        ShowDebtReportCommand = new RelayCommand(_ => ShowDebtReport());
        _dataChangeService.DataChanged += OnDataChanged;
    }

    public BaseReportViewModel? CurrentReport
    {
        get => _currentReport;
        set
        {
            var old = _currentReport;
            if (!SetProperty(ref _currentReport, value)) return;
            DisposeReport(old);
            OnPropertyChanged(nameof(IsBalanceActive));
            OnPropertyChanged(nameof(IsCategoryActive));
            OnPropertyChanged(nameof(IsDetailActive));
            OnPropertyChanged(nameof(IsDebtActive));
        }
    }
    public bool IsBalanceActive => CurrentReport is BalanceReportViewModel;
    public bool IsCategoryActive => CurrentReport is CategoryReportViewModel;
    public bool IsDetailActive => CurrentReport is TransactionDetailReportViewModel;
    public bool IsDebtActive => CurrentReport is DebtReportViewModel;
    public ICommand ShowBalanceReportCommand { get; }
    public ICommand ShowCategoryReportCommand { get; }
    public ICommand ShowTransactionDetailReportCommand { get; }
    public ICommand ShowDebtReportCommand { get; }
    public void OnNavigatedTo()
    {
        if (!_isInitialized) { _isInitialized = true; ShowBalanceReport(); }
        else if (CurrentReport != null && !CurrentReport.IsInitialized) RunAsync(CurrentReport.InitializeAsync);
    }
    public void OnNavigatedFrom() { }
    private void OnDataChanged() => CurrentReport?.Invalidate();
    private void ShowBalanceReport() => Show(_reportFactory.CreateBalanceReportViewModel());
    private void ShowCategoryReport() => Show(_reportFactory.CreateCategoryReportViewModel());
    private void ShowTransactionDetailReport() => Show(_reportFactory.CreateTransactionDetailReportViewModel());
    private void ShowDebtReport() => Show(_reportFactory.CreateDebtReportViewModel());
    private void Show(BaseReportViewModel vm) { CurrentReport = vm; if (!vm.IsInitialized) RunAsync(vm.InitializeAsync); }
    private static void DisposeReport(BaseReportViewModel? report) => report?.Dispose();
    protected override void OnDispose() { _dataChangeService.DataChanged -= OnDataChanged; DisposeReport(CurrentReport); CurrentReport = null; base.OnDispose(); }
}
