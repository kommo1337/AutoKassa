using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;
using AutoKassa.Services;
using AutoKassa.Services.Debts;
using AutoKassa.Services.Receipts;

namespace AutoKassa.ViewModels;

public sealed class DebtsViewModel : ViewModelBase, IPageViewModel, INavigationAware, INavigationParameterReceiver
{
    private readonly IDebtService _debtService;
    private readonly ITransactionService _transactionService;
    private readonly ICounterpartyService _counterpartyService;
    private readonly IReportService _reportService;
    private readonly IExportService _exportService;
    private readonly IDialogService _dialogService;
    private readonly IToastNotificationService _toastService;
    private readonly IDataChangeService _dataChangeService;
    private readonly IDebtEditViewModelFactory _debtEditFactory;
    private readonly IDebtReceiptViewModelFactory _receiptFactory;
    private readonly IDebtReceiptService _receiptService;
    private readonly IDebtReceiptPrintService _printService;
    private readonly IDebtReceiptExportService _receiptExportService;
    private readonly Dictionary<int, DebtListItemViewModel> _itemsById = new();
    private List<DebtItem> _allDebts = new();
    private List<DebtItem> _statusBaseDebts = new();
    private bool _isInitialized;
    private bool _needsRefresh;
    private bool _isLoading;
    private bool _isModalOpen;
    private bool _isExporting;
    private bool _isReceiptActionBusy;
    private bool _isEditLoading;
    private bool _sortByDueDate = true;
    private bool _isPeriodPickerOpen;
    private bool _suspendFilterApply;
    private int? _pendingCounterpartyId;
    private string? _loadError;
    private string? _exportError;
    private string _counterpartySearch = string.Empty;
    private string _debtSearch = string.Empty;
    private string _statusFilter = "Active";
    private string _periodPreset = "All";
    private OperationType? _direction;
    private CounterpartyType? _counterpartyType;
    private CounterpartyDebtItemViewModel? _selectedCounterparty;
    private DebtListItemViewModel? _selectedDebt;
    private ViewModelBase? _modalContent;
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _searchCts;

    public DebtsViewModel(IDebtService debtService, ITransactionService transactionService,
        ICounterpartyService counterpartyService, IReportService reportService, IExportService exportService,
        IDialogService dialogService, IToastNotificationService toastService, IDataChangeService dataChangeService,
        IDebtEditViewModelFactory debtEditFactory, IDebtReceiptViewModelFactory receiptFactory,
        IDebtReceiptService receiptService, IDebtReceiptPrintService printService,
        IDebtReceiptExportService receiptExportService)
    {
        _debtService = debtService;
        _transactionService = transactionService;
        _counterpartyService = counterpartyService;
        _reportService = reportService;
        _exportService = exportService;
        _dialogService = dialogService;
        _toastService = toastService;
        _dataChangeService = dataChangeService;
        _debtEditFactory = debtEditFactory;
        _receiptFactory = receiptFactory;
        _receiptService = receiptService;
        _printService = printService;
        _receiptExportService = receiptExportService;

        AddDebtCommand = new RelayCommand(_ => OpenAddDebt());
        AddDebtForCounterpartyCommand = new RelayCommand<CounterpartyDebtItemViewModel>(counterparty =>
        {
            SelectedCounterparty = counterparty;
            OpenAddDebt();
        });
        AddCounterpartyCommand = new RelayCommand(_ => OpenCounterparty(null));
        EditCounterpartyCommand = new RelayCommand<CounterpartyDebtItemViewModel>(OpenCounterparty);
        DeleteCounterpartyCommand = new AsyncRelayCommand<CounterpartyDebtItemViewModel>(DeleteCounterpartyAsync);
        SelectAllCounterpartiesCommand = new RelayCommand(_ => SelectedCounterparty = null);
        SelectCounterpartyCommand = new RelayCommand<CounterpartyDebtItemViewModel>(counterparty => SelectedCounterparty = counterparty);
        SelectCounterpartyByIdCommand = new RelayCommand<int?>(id =>
        {
            if (id.HasValue) SelectedCounterparty = AllCounterparties.FirstOrDefault(counterparty => counterparty.Id == id);
        });
        RevealSelectedCounterpartyCommand = new RelayCommand(_ => ResetCounterpartyFilters());
        EditDebtCommand = new AsyncRelayCommand<DebtListItemViewModel>(OpenEditDebtAsync, item => item != null && !_isEditLoading);
        RepayDebtCommand = new RelayCommand<DebtListItemViewModel>(OpenRepayment, item => item?.CanRepay == true);
        WriteOffDebtCommand = new AsyncRelayCommand<DebtListItemViewModel>(WriteOffAsync, item => item?.CanWriteOff == true);
        DeleteDebtCommand = new AsyncRelayCommand<DebtListItemViewModel>(DeleteDebtAsync);
        OpenReceiptCommand = new AsyncRelayCommand<DebtListItemViewModel>(OpenReceiptAsync);
        QuickPrintCommand = new AsyncRelayCommand<DebtListItemViewModel>(QuickPrintAsync, item => item != null && !IsReceiptActionBusy);
        SaveReceiptPdfCommand = new AsyncRelayCommand<DebtListItemViewModel>(item => QuickExportReceiptAsync(item, false), item => item != null && !IsReceiptActionBusy);
        SaveReceiptWordCommand = new AsyncRelayCommand<DebtListItemViewModel>(item => QuickExportReceiptAsync(item, true), item => item != null && !IsReceiptActionBusy);
        DeletePaymentCommand = new AsyncRelayCommand<DebtPaymentInfo>(DeletePaymentAsync);
        ToggleSelectedDebtCommand = new RelayCommand(_ =>
        {
            if (SelectedDebt != null) SelectedDebt.IsExpanded = !SelectedDebt.IsExpanded;
        }, _ => SelectedDebt != null);
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        ResetFiltersCommand = new RelayCommand(_ => ResetFilters());
        ResetCounterpartyFiltersCommand = new RelayCommand(_ => ResetCounterpartyFilters());
        ExportPdfCommand = new AsyncRelayCommand(() => ExportAsync(false), () => !IsExporting);
        ExportExcelCommand = new AsyncRelayCommand(() => ExportAsync(true), () => !IsExporting);
        SetDirectionCommand = new RelayCommand<string>(value => Direction = value switch
        {
            "Income" => OperationType.Income,
            "Expense" => OperationType.Expense,
            _ => null
        });
        SetStatusCommand = new RelayCommand<string>(value => StatusFilter = value ?? "Active");
        SetSortCommand = new RelayCommand<string>(value => SortByDueDate = value != "Date");
        SetPeriodCommand = new RelayCommand<string>(SetPeriod);
        TogglePeriodPickerCommand = new RelayCommand(_ => IsPeriodPickerOpen = !IsPeriodPickerOpen);
        ApplyPeriodCommand = new RelayCommand(_ => IsPeriodPickerOpen = false);

        CounterpartyTypeOptions = new[]
        {
            new CounterpartyTypeFilterOption { Value = null, Name = "Все типы" },
            new CounterpartyTypeFilterOption { Value = Models.Enums.CounterpartyType.Client, Name = "Клиенты" },
            new CounterpartyTypeFilterOption { Value = Models.Enums.CounterpartyType.Branch, Name = "Филиалы" },
            new CounterpartyTypeFilterOption { Value = Models.Enums.CounterpartyType.Supplier, Name = "Поставщики" },
            new CounterpartyTypeFilterOption { Value = Models.Enums.CounterpartyType.Other, Name = "Прочие" }
        };
        DebtListView = CollectionViewSource.GetDefaultView(FilteredDebts);
        ConfigureGrouping();
        _dataChangeService.DataChanged += OnDataChanged;
    }

    public ObservableCollection<CounterpartyDebtItemViewModel> AllCounterparties { get; } = new();
    public ObservableCollection<CounterpartyDebtItemViewModel> Counterparties { get; } = new();
    public ObservableCollection<DebtListItemViewModel> FilteredDebts { get; } = new();
    public ICollectionView DebtListView { get; }
    public IReadOnlyList<CounterpartyTypeFilterOption> CounterpartyTypeOptions { get; }

    public CounterpartyDebtItemViewModel? SelectedCounterparty
    {
        get => _selectedCounterparty;
        set
        {
            if (!SetProperty(ref _selectedCounterparty, value)) return;
            ConfigureGrouping();
            ApplyFilters();
            NotifyCounterpartySelectionChanged();
        }
    }

    public DebtListItemViewModel? SelectedDebt
    {
        get => _selectedDebt;
        set
        {
            if (!SetProperty(ref _selectedDebt, value)) return;
            (ToggleSelectedDebtCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public string ContextTitle => SelectedCounterparty == null ? "Все контрагенты" : SelectedCounterparty.Name;
    public bool IsAllCounterpartiesSelected => SelectedCounterparty == null;
    public bool HasSelectedCounterparty => SelectedCounterparty != null;
    public bool IsSelectedCounterpartyFilteredOut => SelectedCounterparty != null && !Counterparties.Contains(SelectedCounterparty);
    public string CounterpartySearch
    {
        get => _counterpartySearch;
        set
        {
            if (!SetProperty(ref _counterpartySearch, value)) return;
            ApplyCounterpartyFilter();
            OnPropertyChanged(nameof(HasCounterpartyFilters));
        }
    }
    public string DebtSearch
    {
        get => _debtSearch;
        set
        {
            if (SetProperty(ref _debtSearch, value) && !_suspendFilterApply) DebounceApply();
        }
    }
    public CounterpartyType? CounterpartyType
    {
        get => _counterpartyType;
        set
        {
            if (!SetProperty(ref _counterpartyType, value)) return;
            ApplyCounterpartyFilter();
            OnPropertyChanged(nameof(HasCounterpartyFilters));
        }
    }
    public OperationType? Direction
    {
        get => _direction;
        set
        {
            if (SetProperty(ref _direction, value)) ApplyFilters();
        }
    }
    public string StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (SetProperty(ref _statusFilter, value)) ApplyFilters();
        }
    }
    public bool SortByDueDate
    {
        get => _sortByDueDate;
        set
        {
            if (SetProperty(ref _sortByDueDate, value)) ApplyFilters();
        }
    }
    public DateTime? DateFrom
    {
        get => _dateFrom;
        set
        {
            if (!SetProperty(ref _dateFrom, value?.Date)) return;
            if (!_suspendFilterApply) _periodPreset = "Custom";
            OnPropertyChanged(nameof(PeriodLabel));
            ApplyFilters();
        }
    }
    public DateTime? DateTo
    {
        get => _dateTo;
        set
        {
            if (!SetProperty(ref _dateTo, value?.Date)) return;
            if (!_suspendFilterApply) _periodPreset = "Custom";
            OnPropertyChanged(nameof(PeriodLabel));
            ApplyFilters();
        }
    }
    public string PeriodLabel => _periodPreset switch
    {
        "Today" => "Сегодня",
        "Week" => "Эта неделя",
        "Month" => "Текущий месяц",
        "LastMonth" => "Прошлый месяц",
        "Year" => "Текущий год",
        "Custom" when DateFrom.HasValue && DateTo.HasValue => $"{DateFrom:dd.MM.yyyy} — {DateTo:dd.MM.yyyy}",
        "Custom" when DateFrom.HasValue => $"С {DateFrom:dd.MM.yyyy}",
        "Custom" when DateTo.HasValue => $"По {DateTo:dd.MM.yyyy}",
        "Custom" => "Произвольный период",
        _ => "За всё время"
    };
    public bool IsPeriodPickerOpen { get => _isPeriodPickerOpen; set => SetProperty(ref _isPeriodPickerOpen, value); }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value)) NotifyEmptyStateChanged();
        }
    }
    public string? LoadError
    {
        get => _loadError;
        private set
        {
            if (!SetProperty(ref _loadError, value)) return;
            OnPropertyChanged(nameof(HasLoadError));
            NotifyEmptyStateChanged();
        }
    }
    public bool HasLoadError => !string.IsNullOrEmpty(LoadError);
    public bool IsExporting { get => _isExporting; private set => SetProperty(ref _isExporting, value); }
    public string? ExportError
    {
        get => _exportError;
        private set
        {
            if (SetProperty(ref _exportError, value)) OnPropertyChanged(nameof(HasExportError));
        }
    }
    public bool HasExportError => !string.IsNullOrEmpty(ExportError);
    public bool IsReceiptActionBusy { get => _isReceiptActionBusy; private set => SetProperty(ref _isReceiptActionBusy, value); }
    public bool IsModalOpen
    {
        get => _isModalOpen;
        private set
        {
            if (SetProperty(ref _isModalOpen, value)) OnPropertyChanged(nameof(IsWorkspaceEnabled));
        }
    }
    public bool IsWorkspaceEnabled => !IsModalOpen;
    public ViewModelBase? ModalContent { get => _modalContent; private set => SetProperty(ref _modalContent, value); }

    public decimal GlobalReceivable => _allDebts.Where(debt => debt.Direction == OperationType.Income && debt.Status == DebtStatus.Active).Sum(debt => debt.RemainingAmount);
    public decimal GlobalPayable => _allDebts.Where(debt => debt.Direction == OperationType.Expense && debt.Status == DebtStatus.Active).Sum(debt => debt.RemainingAmount);
    public int GlobalActiveDebtCount => _allDebts.Count(debt => debt.Status == DebtStatus.Active);
    public decimal GlobalActiveRemaining => GlobalReceivable + GlobalPayable;
    public decimal SelectedCounterpartyReceivable => ContextDebts.Where(debt => debt.Direction == OperationType.Income && debt.Status == DebtStatus.Active).Sum(debt => debt.RemainingAmount);
    public decimal SelectedCounterpartyPayable => ContextDebts.Where(debt => debt.Direction == OperationType.Expense && debt.Status == DebtStatus.Active).Sum(debt => debt.RemainingAmount);
    public int SelectedCounterpartyActiveDebtCount => ContextDebts.Count(debt => debt.Status == DebtStatus.Active);
    public string SelectedCounterpartySummary => $"Нам должен: {SelectedCounterpartyReceivable:N2} ₽ · Мы должны: {SelectedCounterpartyPayable:N2} ₽ · Активных: {SelectedCounterpartyActiveDebtCount}";

    public int ActiveStatusCount => _statusBaseDebts.Count(debt => debt.Status == DebtStatus.Active);
    public int RepaidStatusCount => _statusBaseDebts.Count(debt => debt.Status == DebtStatus.Repaid);
    public int WrittenOffStatusCount => _statusBaseDebts.Count(debt => debt.Status == DebtStatus.WrittenOff);
    public int OverdueStatusCount => _statusBaseDebts.Count(debt => debt.IsOverdue);
    public int AllStatusCount => _statusBaseDebts.Count;
    public int VisibleDebtCount => FilteredDebts.Count;
    public string VisibleSummaryText => $"Показано {VisibleDebtCount}";
    public bool HasCounterparties => AllCounterparties.Count > 0;
    public bool HasVisibleCounterparties => Counterparties.Count > 0;
    public bool HasDebts => FilteredDebts.Count > 0;
    public bool HasFilters => Direction.HasValue || StatusFilter != "Active" || !SortByDueDate ||
        !string.IsNullOrWhiteSpace(DebtSearch) || DateFrom.HasValue || DateTo.HasValue;
    public bool HasCounterpartyFilters => CounterpartyType.HasValue || !string.IsNullOrWhiteSpace(CounterpartySearch);
    public bool ShowEmptyState => !IsLoading && !HasLoadError && !HasDebts;
    public string EmptyStateTitle
    {
        get
        {
            if (_allDebts.Count == 0) return "Долгов пока нет";
            if (SelectedCounterparty != null && !ContextDebts.Any()) return "У контрагента пока нет долгов";
            if (_statusBaseDebts.Count > 0) return "В этой вкладке пусто";
            return "По фильтрам ничего не найдено";
        }
    }
    public string EmptyStateText
    {
        get
        {
            if (_allDebts.Count == 0) return "Добавьте первый долг или создайте контрагента.";
            if (SelectedCounterparty != null && !ContextDebts.Any()) return "Добавьте долг этому контрагенту или выберите другого.";
            if (_statusBaseDebts.Count > 0) return "Выберите другой статус или сбросьте фильтры.";
            return "Измените условия поиска или сбросьте фильтры.";
        }
    }
    public bool EmptyStateCanAdd => _allDebts.Count == 0 || (SelectedCounterparty != null && !ContextDebts.Any());
    public bool EmptyStateCanReset => !EmptyStateCanAdd && HasFilters;

    public ICommand AddDebtCommand { get; }
    public ICommand AddDebtForCounterpartyCommand { get; }
    public ICommand AddCounterpartyCommand { get; }
    public ICommand EditCounterpartyCommand { get; }
    public ICommand DeleteCounterpartyCommand { get; }
    public ICommand SelectAllCounterpartiesCommand { get; }
    public ICommand SelectCounterpartyCommand { get; }
    public ICommand SelectCounterpartyByIdCommand { get; }
    public ICommand RevealSelectedCounterpartyCommand { get; }
    public ICommand EditDebtCommand { get; }
    public ICommand RepayDebtCommand { get; }
    public ICommand WriteOffDebtCommand { get; }
    public ICommand DeleteDebtCommand { get; }
    public ICommand OpenReceiptCommand { get; }
    public ICommand QuickPrintCommand { get; }
    public ICommand SaveReceiptPdfCommand { get; }
    public ICommand SaveReceiptWordCommand { get; }
    public ICommand DeletePaymentCommand { get; }
    public ICommand ToggleSelectedDebtCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ResetFiltersCommand { get; }
    public ICommand ResetCounterpartyFiltersCommand { get; }
    public ICommand ExportPdfCommand { get; }
    public ICommand ExportExcelCommand { get; }
    public ICommand SetDirectionCommand { get; }
    public ICommand SetStatusCommand { get; }
    public ICommand SetSortCommand { get; }
    public ICommand SetPeriodCommand { get; }
    public ICommand TogglePeriodPickerCommand { get; }
    public ICommand ApplyPeriodCommand { get; }

    private IEnumerable<DebtItem> ContextDebts => _allDebts.Where(debt => SelectedCounterparty == null || debt.CounterpartyId == SelectedCounterparty.Id);

    public void Initialize(object parameter) => _pendingCounterpartyId = parameter switch
    {
        int id => id,
        string text when int.TryParse(text, out var id) => id,
        _ => null
    };

    public void OnNavigatedTo()
    {
        if (!_isInitialized || _needsRefresh || _pendingCounterpartyId.HasValue)
        {
            _isInitialized = true;
            RefreshCommand.Execute(null);
        }
    }

    public void OnNavigatedFrom() { }

    private void OnDataChanged() => _needsRefresh = true;

    private async Task LoadAsync()
    {
        var cts = new CancellationTokenSource();
        var old = Interlocked.Exchange(ref _loadCts, cts);
        old?.Cancel();
        old?.Dispose();
        var selectedId = _pendingCounterpartyId ?? SelectedCounterparty?.Id;
        _pendingCounterpartyId = null;
        _needsRefresh = false;
        try
        {
            IsLoading = true;
            LoadError = null;
            var counterparties = await _counterpartyService.GetAllAsync(cts.Token);
            var debts = await _debtService.GetDebtsAsync(ct: cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            _allDebts = debts.ToList();
            AllCounterparties.Clear();
            foreach (var counterparty in counterparties)
            {
                var active = debts.Where(debt => debt.CounterpartyId == counterparty.Id && debt.Status == DebtStatus.Active).ToList();
                AllCounterparties.Add(new CounterpartyDebtItemViewModel(counterparty)
                {
                    Receivable = active.Where(debt => debt.Direction == OperationType.Income).Sum(debt => debt.RemainingAmount),
                    Payable = active.Where(debt => debt.Direction == OperationType.Expense).Sum(debt => debt.RemainingAmount),
                    ActiveDebtCount = active.Count
                });
            }

            var currentIds = _allDebts.Select(debt => debt.TransactionId).ToHashSet();
            foreach (var staleId in _itemsById.Keys.Where(id => !currentIds.Contains(id)).ToList())
            {
                _itemsById[staleId].Dispose();
                _itemsById.Remove(staleId);
            }
            foreach (var debt in _allDebts)
            {
                if (_itemsById.TryGetValue(debt.TransactionId, out var item)) item.UpdateDebt(debt);
                else _itemsById.Add(debt.TransactionId, CreateItem(debt));
            }

            ApplyCounterpartyFilter();
            _selectedCounterparty = AllCounterparties.FirstOrDefault(counterparty => counterparty.Id == selectedId);
            OnPropertyChanged(nameof(SelectedCounterparty));
            ConfigureGrouping();
            NotifyCounterpartySelectionChanged();
            ApplyFilters();
            OnPropertyChanged(nameof(HasCounterparties));

            var expandedItems = _itemsById.Values.Where(item => item.IsExpanded).ToList();
            await Task.WhenAll(expandedItems.Select(item => item.RefreshPaymentsAsync()));
            cts.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка загрузки рабочего места долгов");
            LoadError = "Не удалось загрузить долги. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).";
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts) && !cts.IsCancellationRequested) IsLoading = false;
        }
    }

    private void ApplyCounterpartyFilter()
    {
        Counterparties.Clear();
        foreach (var counterparty in AllCounterparties.Where(counterparty =>
                     (!CounterpartyType.HasValue || counterparty.Counterparty.Type == CounterpartyType) &&
                     (string.IsNullOrWhiteSpace(CounterpartySearch) ||
                      counterparty.Name.Contains(CounterpartySearch, StringComparison.OrdinalIgnoreCase) ||
                      (counterparty.Phone?.Contains(CounterpartySearch, StringComparison.OrdinalIgnoreCase) ?? false)))
                     .OrderBy(counterparty => counterparty.Name))
            Counterparties.Add(counterparty);
        OnPropertyChanged(nameof(HasVisibleCounterparties));
        OnPropertyChanged(nameof(IsSelectedCounterpartyFilteredOut));
    }

    private void ApplyFilters()
    {
        if (_suspendFilterApply) return;
        _statusBaseDebts = ContextDebts
            .Where(debt => !Direction.HasValue || debt.Direction == Direction)
            .Where(debt => !DateFrom.HasValue || debt.Date.Date >= DateFrom.Value.Date)
            .Where(debt => !DateTo.HasValue || debt.Date.Date <= DateTo.Value.Date)
            .Where(debt => string.IsNullOrWhiteSpace(DebtSearch) ||
                           (debt.Description?.Contains(DebtSearch, StringComparison.OrdinalIgnoreCase) ?? false) ||
                           debt.CategoryName.Contains(DebtSearch, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var query = StatusFilter switch
        {
            "Active" => _statusBaseDebts.Where(debt => debt.Status == DebtStatus.Active),
            "Repaid" => _statusBaseDebts.Where(debt => debt.Status == DebtStatus.Repaid),
            "WrittenOff" => _statusBaseDebts.Where(debt => debt.Status == DebtStatus.WrittenOff),
            "Overdue" => _statusBaseDebts.Where(debt => debt.IsOverdue),
            _ => _statusBaseDebts
        };
        var ordered = SortByDueDate
            ? query.OrderBy(debt => debt.IsOverdue ? 0 : 1)
                .ThenBy(debt => debt.DebtDueDate.HasValue ? 0 : 1)
                .ThenBy(debt => debt.DebtDueDate)
                .ThenByDescending(debt => debt.Date)
                .ThenByDescending(debt => debt.TransactionId)
            : query.OrderByDescending(debt => debt.Date).ThenByDescending(debt => debt.TransactionId);

        var items = ordered.Select(debt => _itemsById[debt.TransactionId]).ToList();
        foreach (var item in items) item.GroupTitle = item.Debt.Date.ToString("dd MMMM yyyy");
        var selectedId = SelectedDebt?.Id;
        FilteredDebts.Clear();
        foreach (var item in items) FilteredDebts.Add(item);
        SelectedDebt = items.FirstOrDefault(item => item.Id == selectedId);
        DebtListView.Refresh();

        NotifyFinancialSummariesChanged();
        NotifyFilterStateChanged();
        (WriteOffDebtCommand as AsyncRelayCommand<DebtListItemViewModel>)?.RaiseCanExecuteChanged();
        (RepayDebtCommand as RelayCommand<DebtListItemViewModel>)?.RaiseCanExecuteChanged();
    }

    private DebtListItemViewModel CreateItem(DebtItem debt) => new(debt)
    {
        EditCommand = EditDebtCommand,
        RepayCommand = RepayDebtCommand,
        WriteOffCommand = WriteOffDebtCommand,
        DeleteCommand = DeleteDebtCommand,
        ReceiptCommand = OpenReceiptCommand,
        PrintCommand = QuickPrintCommand,
        ExportPdfCommand = SaveReceiptPdfCommand,
        ExportWordCommand = SaveReceiptWordCommand,
        DeletePaymentCommand = DeletePaymentCommand,
        LoadPayments = async id => await _debtService.GetPaymentsAsync(id)
    };

    private void ConfigureGrouping()
    {
        DebtListView.GroupDescriptions.Clear();
        DebtListView.GroupDescriptions.Add(new PropertyGroupDescription(SelectedCounterparty == null ? "Debt.CounterpartyName" : "GroupTitle"));
    }

    private void DebounceApply()
    {
        var cts = new CancellationTokenSource();
        var old = Interlocked.Exchange(ref _searchCts, cts);
        old?.Cancel();
        old?.Dispose();
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token);
                if (cts.IsCancellationRequested) return;
                if (dispatcher.CheckAccess()) ApplyFilters();
                else await dispatcher.InvokeAsync(ApplyFilters);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void OpenAddDebt()
    {
        try
        {
            if (SelectedCounterparty?.IsActive == false)
            {
                _dialogService.ShowWarning("Для неактивного контрагента нельзя создать новый долг");
                return;
            }
            var viewModel = _debtEditFactory.CreateForAdd(SelectedCounterparty?.Id);
            ConfigureDebtEditor(viewModel);
            viewModel.OnSaved = async () =>
            {
                var debtId = viewModel.SavedTransaction?.Id;
                CloseModal();
                var visible = await AfterMutationAsync(debtId);
                if (debtId.HasValue && !visible && !HasLoadError)
                    _toastService.ShowWithAction("Долг сохранён, но скрыт текущими фильтрами", "Показать", () =>
                    {
                        RevealDebt(debtId.Value);
                        return Task.CompletedTask;
                    });
            };
            viewModel.OnSavedKeepOpen = () => AfterMutationAsync(viewModel.SavedTransaction?.Id);
            ShowModal(viewModel);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка открытия редактора долга");
            _dialogService.ShowError("Не удалось открыть редактор долга. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
    }

    private async Task OpenEditDebtAsync(DebtListItemViewModel? item)
    {
        if (item == null || _isEditLoading) return;
        _isEditLoading = true;
        (EditDebtCommand as AsyncRelayCommand<DebtListItemViewModel>)?.RaiseCanExecuteChanged();
        try
        {
            var transaction = await _transactionService.GetByIdAsync(item.Id);
            if (transaction == null)
            {
                _toastService.ShowError("Долг не найден. Обновите список.");
                return;
            }
            var viewModel = _debtEditFactory.CreateForEdit(transaction);
            ConfigureDebtEditor(viewModel);
            viewModel.OnSaved = async () =>
            {
                CloseModal();
                await RefreshReceiptSafelyAsync(item.Id);
                await AfterMutationAsync(item.Id);
            };
            ShowModal(viewModel);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка открытия редактора долга {DebtId}", item.Id);
            _dialogService.ShowError("Не удалось открыть редактор долга. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
        finally
        {
            _isEditLoading = false;
            (EditDebtCommand as AsyncRelayCommand<DebtListItemViewModel>)?.RaiseCanExecuteChanged();
        }
    }

    private void ConfigureDebtEditor(DebtEditViewModel viewModel)
    {
        viewModel.OnCancelled = CloseModal;
        viewModel.OnCounterpartyCreated = async () =>
        {
            _dataChangeService.NotifyDataChanged();
            await LoadAsync();
        };
    }

    private void OpenRepayment(DebtListItemViewModel? item)
    {
        if (item?.CanRepay != true) return;
        try
        {
            var viewModel = new DebtRepaymentViewModel(_debtService, _dialogService, _toastService, _dataChangeService);
            viewModel.Initialize(item.Debt);
            viewModel.OnSaved = async () =>
            {
                var isFullRepayment = viewModel.Amount >= item.Debt.RemainingAmount;
                CloseModal();
                await AfterMutationAsync(item.Id, notify: false);
                if (isFullRepayment)
                    _toastService.ShowWithAction("Долг погашен", "Открыть погашенные", () =>
                    {
                        RevealDebt(item.Id);
                        return Task.CompletedTask;
                    });
                else
                    _toastService.ShowSuccess("Погашение сохранено");
            };
            viewModel.OnCancelled = CloseModal;
            ShowModal(viewModel);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка открытия формы погашения долга {DebtId}", item.Id);
            _dialogService.ShowError("Не удалось открыть форму погашения. Попробуйте ещё раз.");
        }
    }

    private void OpenCounterparty(CounterpartyDebtItemViewModel? item)
    {
        try
        {
            var viewModel = new CounterpartyEditViewModel(_counterpartyService, _dialogService, _toastService, item?.Counterparty);
            viewModel.OnSaved = async () =>
            {
                var counterpartyId = viewModel.SavedCounterparty?.Id;
                CloseModal();
                await AfterMutationAsync();
                if (counterpartyId.HasValue)
                    SelectedCounterparty = AllCounterparties.FirstOrDefault(counterparty => counterparty.Id == counterpartyId);
            };
            viewModel.OnCancelled = CloseModal;
            ShowModal(viewModel);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка открытия редактора контрагента");
            _dialogService.ShowError("Не удалось открыть редактор контрагента. Попробуйте ещё раз.");
        }
    }

    private async Task OpenReceiptAsync(DebtListItemViewModel? item)
    {
        if (item == null) return;
        DebtReceiptViewModel? viewModel = null;
        try
        {
            viewModel = _receiptFactory.Create();
            viewModel.OnClose = CloseModal;
            ShowModal(viewModel);
            await viewModel.InitializeAsync(item.Id);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка открытия расписки долга {DebtId}", item.Id);
            if (viewModel != null && ReferenceEquals(ModalContent, viewModel)) CloseModal();
            _dialogService.ShowError("Не удалось открыть расписку. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
    }

    private async Task WriteOffAsync(DebtListItemViewModel? item)
    {
        if (item == null) return;
        if (!item.CanWriteOff)
        {
            _dialogService.ShowWarning("Сначала удалите погашения по этому долгу");
            return;
        }
        if (!_dialogService.ShowConfirmation(
                $"Списать долг «{item.Debt.CounterpartyName}» на {item.Debt.RemainingAmount:N2} ₽? Движения денег по кассе не будет.",
                "Списание долга")) return;
        try
        {
            await _debtService.WriteOffAsync(item.Id);
            await AfterMutationAsync(item.Id);
            _toastService.ShowSuccess("Долг списан");
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            _dialogService.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка списания долга {DebtId}", item.Id);
            _dialogService.ShowError("Не удалось списать долг. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
    }

    private async Task DeleteDebtAsync(DebtListItemViewModel? item)
    {
        if (item == null || !_dialogService.ShowConfirmation(
                $"Удалить долг «{item.Debt.CounterpartyName}»? Связанные погашения также будут удалены. Сразу после удаления долг можно восстановить через уведомление.",
                "Удаление долга")) return;
        try
        {
            await _transactionService.DeleteAsync(item.Id);
            await AfterMutationAsync();
            _toastService.ShowDeleteWithUndo("Долг удалён", async () =>
            {
                try
                {
                    await _transactionService.RestoreAsync(item.Id);
                    await RefreshReceiptSafelyAsync(item.Id);
                    await AfterMutationAsync(item.Id);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "Ошибка восстановления долга {DebtId}", item.Id);
                    _toastService.ShowError("Не удалось восстановить долг. Попробуйте ещё раз.");
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            _dialogService.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка удаления долга {DebtId}", item.Id);
            _dialogService.ShowError("Не удалось удалить долг. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
    }

    private async Task DeletePaymentAsync(DebtPaymentInfo? payment)
    {
        if (payment == null || !_dialogService.ShowConfirmation(
                $"Удалить погашение на {payment.Amount:N2} ₽? Связанная кассовая операция будет удалена. Действие можно отменить через уведомление.",
                "Удаление погашения")) return;
        var debtId = _itemsById.Values.FirstOrDefault(item => item.Payments.Any(p => p.TransactionId == payment.TransactionId))?.Id;
        try
        {
            await _transactionService.DeleteAsync(payment.TransactionId);
            if (debtId.HasValue) await RefreshReceiptSafelyAsync(debtId.Value);
            await AfterMutationAsync(debtId);
            _toastService.ShowDeleteWithUndo("Погашение удалено", async () =>
            {
                try
                {
                    await _transactionService.RestoreAsync(payment.TransactionId);
                    if (debtId.HasValue) await RefreshReceiptSafelyAsync(debtId.Value);
                    await AfterMutationAsync(debtId);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "Ошибка восстановления погашения {PaymentId}", payment.TransactionId);
                    _toastService.ShowError("Не удалось восстановить погашение. Попробуйте ещё раз.");
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            _dialogService.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка удаления погашения {PaymentId}", payment.TransactionId);
            _dialogService.ShowError("Не удалось удалить погашение. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
    }

    private async Task DeleteCounterpartyAsync(CounterpartyDebtItemViewModel? item)
    {
        if (item == null || !_dialogService.ShowConfirmation($"Удалить контрагента «{item.Name}»?", "Удаление контрагента")) return;
        try
        {
            await _counterpartyService.DeleteAsync(item.Id);
            if (SelectedCounterparty?.Id == item.Id) SelectedCounterparty = null;
            await AfterMutationAsync();
            _toastService.ShowSuccess("Контрагент удалён");
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            var message = ex.Message.Contains("связанные операции", StringComparison.OrdinalIgnoreCase)
                ? $"{ex.Message}. Откройте редактирование и деактивируйте контрагента, чтобы сохранить историю."
                : ex.Message;
            _dialogService.ShowError(message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка удаления контрагента {CounterpartyId}", item.Id);
            _dialogService.ShowError("Не удалось удалить контрагента. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
    }

    private async Task QuickPrintAsync(DebtListItemViewModel? item)
    {
        if (item == null || IsReceiptActionBusy) return;
        IsReceiptActionBusy = true;
        RaiseReceiptCommandsCanExecuteChanged();
        try
        {
            var document = await _receiptService.GetOrCreateAsync(item.Id);
            if (await _printService.PrintAsync(document)) _toastService.ShowSuccess("Расписка отправлена на печать");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка быстрой печати долга {DebtId}", item.Id);
            _dialogService.ShowError("Не удалось распечатать расписку. Проверьте принтер и попробуйте ещё раз.");
        }
        finally
        {
            IsReceiptActionBusy = false;
            RaiseReceiptCommandsCanExecuteChanged();
        }
    }

    private async Task QuickExportReceiptAsync(DebtListItemViewModel? item, bool word)
    {
        if (item == null || IsReceiptActionBusy) return;
        IsReceiptActionBusy = true;
        RaiseReceiptCommandsCanExecuteChanged();
        try
        {
            var document = await _receiptService.GetOrCreateAsync(item.Id);
            var path = _receiptExportService.GetFilePath(document, word ? "docx" : "pdf");
            if (File.Exists(path) && !_dialogService.ShowConfirmation("Файл уже существует. Заменить его?", "Замена файла")) return;
            await (word ? _receiptExportService.ExportDocxAsync(document, true) : _receiptExportService.ExportPdfAsync(document, true));
            _toastService.ShowWithAction("Расписка сохранена", "Открыть", () =>
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка экспорта расписки долга {DebtId}", item.Id);
            _dialogService.ShowError("Не удалось сохранить расписку. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
        finally
        {
            IsReceiptActionBusy = false;
            RaiseReceiptCommandsCanExecuteChanged();
        }
    }

    private async Task ExportAsync(bool excel)
    {
        if (IsExporting) return;
        ExportError = null;
        if (FilteredDebts.Count == 0)
        {
            _toastService.ShowInfo("В текущей выборке нет долгов для экспорта");
            return;
        }
        IsExporting = true;
        RaiseExportCommandsCanExecuteChanged();
        try
        {
            var report = await _reportService.GenerateDebtReportAsync(DateFrom, DateTo, Direction, StatusFilter switch
            {
                "Active" => DebtStatus.Active,
                "Repaid" => DebtStatus.Repaid,
                "WrittenOff" => DebtStatus.WrittenOff,
                _ => null
            });
            var ids = FilteredDebts.Select(item => item.Id).ToHashSet();
            report.Items = report.Items.Where(item => ids.Contains(item.TransactionId)).ToList();
            report.ActiveReceivable = report.Items.Where(item => item.Direction == OperationType.Income && item.Status == DebtStatus.Active).Sum(item => item.RemainingAmount);
            report.ActivePayable = report.Items.Where(item => item.Direction == OperationType.Expense && item.Status == DebtStatus.Active).Sum(item => item.RemainingAmount);
            var path = excel ? await _exportService.ExportDebtReportToExcelAsync(report) : await _exportService.ExportDebtReportToPdfAsync(report);
            _toastService.ShowWithAction($"Список долгов {(excel ? "Excel" : "PDF")} сохранён", "Открыть", () =>
            {
                if (!FileLauncher.OpenExportedFile(path))
                    _toastService.ShowError("Не удалось открыть файл. Проверьте, что файл существует и имеет допустимый формат.");
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка экспорта видимого списка долгов");
            ExportError = "Не удалось экспортировать текущий список. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).";
            _toastService.ShowError("Не удалось экспортировать список долгов");
        }
        finally
        {
            IsExporting = false;
            RaiseExportCommandsCanExecuteChanged();
        }
    }

    private async Task<bool> AfterMutationAsync(int? highlightDebtId = null, bool notify = true)
    {
        if (notify) _dataChangeService.NotifyDataChanged();
        await LoadAsync();
        if (!highlightDebtId.HasValue) return false;
        SelectedDebt = FilteredDebts.FirstOrDefault(item => item.Id == highlightDebtId.Value);
        return SelectedDebt != null;
    }

    private async Task RefreshReceiptSafelyAsync(int debtId)
    {
        try
        {
            await _receiptService.RefreshAsync(debtId);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка обновления расписки долга {DebtId}", debtId);
            _toastService.ShowError("Данные сохранены, но расписку не удалось обновить");
        }
    }

    private void RevealDebt(int debtId)
    {
        var debt = _allDebts.FirstOrDefault(item => item.TransactionId == debtId);
        if (debt == null) return;
        _suspendFilterApply = true;
        try
        {
            SelectedCounterparty = AllCounterparties.FirstOrDefault(counterparty => counterparty.Id == debt.CounterpartyId);
            Direction = null;
            DebtSearch = string.Empty;
            DateFrom = null;
            DateTo = null;
            _periodPreset = "All";
            StatusFilter = debt.Status switch
            {
                DebtStatus.Repaid => "Repaid",
                DebtStatus.WrittenOff => "WrittenOff",
                _ => "Active"
            };
        }
        finally
        {
            _suspendFilterApply = false;
        }
        OnPropertyChanged(nameof(PeriodLabel));
        ApplyFilters();
        SelectedDebt = FilteredDebts.FirstOrDefault(item => item.Id == debtId);
    }

    private void ResetFilters()
    {
        CancelSearchDebounce();
        _suspendFilterApply = true;
        try
        {
            Direction = null;
            StatusFilter = "Active";
            DebtSearch = string.Empty;
            DateFrom = null;
            DateTo = null;
            SortByDueDate = true;
            _periodPreset = "All";
            IsPeriodPickerOpen = false;
        }
        finally
        {
            _suspendFilterApply = false;
        }
        OnPropertyChanged(nameof(PeriodLabel));
        ApplyFilters();
    }

    private void ResetCounterpartyFilters()
    {
        CounterpartySearch = string.Empty;
        CounterpartyType = null;
    }

    private void SetPeriod(string? period)
    {
        var today = DateTime.Today;
        _suspendFilterApply = true;
        try
        {
            switch (period)
            {
                case "Today":
                    DateFrom = today;
                    DateTo = today;
                    break;
                case "Week":
                    var dayOfWeek = (int)today.DayOfWeek;
                    DateFrom = today.AddDays(dayOfWeek == 0 ? -6 : 1 - dayOfWeek);
                    DateTo = today.AddDays(7 - (dayOfWeek == 0 ? 7 : dayOfWeek));
                    break;
                case "Month":
                    DateFrom = new DateTime(today.Year, today.Month, 1);
                    DateTo = DateFrom.Value.AddMonths(1).AddDays(-1);
                    break;
                case "LastMonth":
                    var lastMonth = today.AddMonths(-1);
                    DateFrom = new DateTime(lastMonth.Year, lastMonth.Month, 1);
                    DateTo = DateFrom.Value.AddMonths(1).AddDays(-1);
                    break;
                case "Year":
                    DateFrom = new DateTime(today.Year, 1, 1);
                    DateTo = new DateTime(today.Year, 12, 31);
                    break;
                default:
                    DateFrom = null;
                    DateTo = null;
                    period = "All";
                    break;
            }
            _periodPreset = period ?? "All";
            IsPeriodPickerOpen = false;
        }
        finally
        {
            _suspendFilterApply = false;
        }
        OnPropertyChanged(nameof(PeriodLabel));
        ApplyFilters();
    }

    private void NotifyFinancialSummariesChanged()
    {
        OnPropertyChanged(nameof(GlobalReceivable));
        OnPropertyChanged(nameof(GlobalPayable));
        OnPropertyChanged(nameof(GlobalActiveDebtCount));
        OnPropertyChanged(nameof(GlobalActiveRemaining));
        OnPropertyChanged(nameof(SelectedCounterpartyReceivable));
        OnPropertyChanged(nameof(SelectedCounterpartyPayable));
        OnPropertyChanged(nameof(SelectedCounterpartyActiveDebtCount));
        OnPropertyChanged(nameof(SelectedCounterpartySummary));
    }

    private void NotifyFilterStateChanged()
    {
        OnPropertyChanged(nameof(ActiveStatusCount));
        OnPropertyChanged(nameof(RepaidStatusCount));
        OnPropertyChanged(nameof(WrittenOffStatusCount));
        OnPropertyChanged(nameof(OverdueStatusCount));
        OnPropertyChanged(nameof(AllStatusCount));
        OnPropertyChanged(nameof(VisibleDebtCount));
        OnPropertyChanged(nameof(VisibleSummaryText));
        OnPropertyChanged(nameof(HasDebts));
        OnPropertyChanged(nameof(HasFilters));
        NotifyEmptyStateChanged();
        RaiseExportCommandsCanExecuteChanged();
    }

    private void NotifyEmptyStateChanged()
    {
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(EmptyStateCanAdd));
        OnPropertyChanged(nameof(EmptyStateCanReset));
    }

    private void NotifyCounterpartySelectionChanged()
    {
        OnPropertyChanged(nameof(ContextTitle));
        OnPropertyChanged(nameof(IsAllCounterpartiesSelected));
        OnPropertyChanged(nameof(HasSelectedCounterparty));
        OnPropertyChanged(nameof(IsSelectedCounterpartyFilteredOut));
        NotifyFinancialSummariesChanged();
    }

    private void RaiseExportCommandsCanExecuteChanged()
    {
        (ExportPdfCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ExportExcelCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseReceiptCommandsCanExecuteChanged()
    {
        (QuickPrintCommand as AsyncRelayCommand<DebtListItemViewModel>)?.RaiseCanExecuteChanged();
        (SaveReceiptPdfCommand as AsyncRelayCommand<DebtListItemViewModel>)?.RaiseCanExecuteChanged();
        (SaveReceiptWordCommand as AsyncRelayCommand<DebtListItemViewModel>)?.RaiseCanExecuteChanged();
    }

    private void ShowModal(ViewModelBase viewModel)
    {
        ModalContent?.Dispose();
        ModalContent = viewModel;
        IsModalOpen = true;
    }

    private void CloseModal()
    {
        IsModalOpen = false;
        ModalContent?.Dispose();
        ModalContent = null;
    }

    private void CancelSearchDebounce()
    {
        var search = Interlocked.Exchange(ref _searchCts, null);
        search?.Cancel();
        search?.Dispose();
    }

    protected override void OnDispose()
    {
        _dataChangeService.DataChanged -= OnDataChanged;
        var load = Interlocked.Exchange(ref _loadCts, null);
        load?.Cancel();
        load?.Dispose();
        CancelSearchDebounce();
        CloseModal();
        foreach (var item in _itemsById.Values) item.Dispose();
        _itemsById.Clear();
        base.OnDispose();
    }
}
