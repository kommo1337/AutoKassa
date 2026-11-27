using System.Globalization;
using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;
using AutoKassa.Services;

namespace AutoKassa.ViewModels.Reports;

public sealed class DebtReportViewModel : BaseReportViewModel
{
    private readonly IReportService _reportService;
    private readonly IExportService _exportService;
    private OperationType? _direction;
    private DebtStatus? _status;
    private DebtReport? _report;
    private List<DebtReportGroup> _groupedDebts = new();

    public DebtReportViewModel(IReportService reportService, IExportService exportService,
        IDialogService dialogService, IToastNotificationService toastService, ISettingsService settingsService)
        : base(dialogService, toastService, settingsService)
    {
        _reportService = reportService;
        _exportService = exportService;
        SetDirectionAllCommand = new RelayCommand(_ => Direction = null);
        SetDirectionIncomeCommand = new RelayCommand(_ => Direction = OperationType.Income);
        SetDirectionExpenseCommand = new RelayCommand(_ => Direction = OperationType.Expense);
        SetStatusAllCommand = new RelayCommand(_ => Status = null);
        SetStatusActiveCommand = new RelayCommand(_ => Status = DebtStatus.Active);
        SetStatusRepaidCommand = new RelayCommand(_ => Status = DebtStatus.Repaid);
        SetStatusWrittenOffCommand = new RelayCommand(_ => Status = DebtStatus.WrittenOff);
    }

    public override string ReportName => "Отчёт по долгам";

    public override async Task InitializeAsync()
    {
        var previousReport = Report;
        await base.InitializeAsync();
        if (ReferenceEquals(previousReport, Report)) await GenerateReportAsync();
    }

    public DebtReport? Report { get => _report; private set => SetProperty(ref _report, value); }
    public List<DebtReportGroup> GroupedDebts { get => _groupedDebts; private set => SetProperty(ref _groupedDebts, value); }
    public OperationType? Direction
    {
        get => _direction;
        set
        {
            if (!SetProperty(ref _direction, value)) return;
            OnPropertyChanged(nameof(IsDirectionAll));
            OnPropertyChanged(nameof(IsDirectionIncome));
            OnPropertyChanged(nameof(IsDirectionExpense));
            AutoRefresh();
        }
    }
    public DebtStatus? Status
    {
        get => _status;
        set
        {
            if (!SetProperty(ref _status, value)) return;
            OnPropertyChanged(nameof(IsStatusAll));
            OnPropertyChanged(nameof(IsStatusActive));
            OnPropertyChanged(nameof(IsStatusRepaid));
            OnPropertyChanged(nameof(IsStatusWrittenOff));
            AutoRefresh();
        }
    }
    public bool IsDirectionAll => Direction == null;
    public bool IsDirectionIncome => Direction == OperationType.Income;
    public bool IsDirectionExpense => Direction == OperationType.Expense;
    public bool IsStatusAll => Status == null;
    public bool IsStatusActive => Status == DebtStatus.Active;
    public bool IsStatusRepaid => Status == DebtStatus.Repaid;
    public bool IsStatusWrittenOff => Status == DebtStatus.WrittenOff;
    public ICommand SetDirectionAllCommand { get; }
    public ICommand SetDirectionIncomeCommand { get; }
    public ICommand SetDirectionExpenseCommand { get; }
    public ICommand SetStatusAllCommand { get; }
    public ICommand SetStatusActiveCommand { get; }
    public ICommand SetStatusRepaidCommand { get; }
    public ICommand SetStatusWrittenOffCommand { get; }

    protected override bool CheckHasData() => Report?.Items.Count > 0;

    protected override async Task LoadDataAsync(CancellationToken ct = default)
    {
        Report = await _reportService.GenerateDebtReportAsync(DateFrom, DateTo, Direction, Status, ct);
        GroupedDebts = BuildGroups(Report);
    }

    private static List<DebtReportGroup> BuildGroups(DebtReport report)
    {
        var today = DateTime.Today;
        return report.Items.GroupBy(item => item.Date.Date)
            .OrderByDescending(group => group.Key)
            .Select(group => new DebtReportGroup
            {
                Date = group.Key,
                DateLabel = FormatDateLabel(group.Key, today),
                DayReceivable = group.Where(item => item.Direction == OperationType.Income && item.Status == DebtStatus.Active)
                    .Sum(item => item.RemainingAmount),
                DayPayable = group.Where(item => item.Direction == OperationType.Expense && item.Status == DebtStatus.Active)
                    .Sum(item => item.RemainingAmount),
                Items = group.OrderByDescending(item => item.Date).ThenByDescending(item => item.TransactionId).ToList()
            }).ToList();
    }

    private static string FormatDateLabel(DateTime date, DateTime today)
    {
        if (date == today) return "Сегодня";
        if (date == today.AddDays(-1)) return "Вчера";
        return date.ToString("d MMMM, dddd", new CultureInfo("ru-RU"));
    }

    protected override async Task ExportToPdfAsync()
    {
        if (Report == null) return;
        ShowExportedToast(await _exportService.ExportDebtReportToPdfAsync(Report), "PDF");
    }

    protected override async Task ExportToExcelAsync()
    {
        if (Report == null) return;
        ShowExportedToast(await _exportService.ExportDebtReportToExcelAsync(Report), "Excel");
    }
}
