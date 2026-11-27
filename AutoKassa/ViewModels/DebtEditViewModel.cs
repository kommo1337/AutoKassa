using System.Globalization;
using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;

namespace AutoKassa.ViewModels;

public sealed class DebtEditViewModel : ViewModelBase
{
    private readonly ITransactionService _transactionService;
    private readonly ICategoryService _categoryService;
    private readonly ICounterpartyService _counterpartyService;
    private readonly IDialogService _dialogService;
    private readonly IToastNotificationService _toastService;
    private readonly Transaction? _existing;
    private readonly int? _initialCounterpartyId;
    private readonly HashSet<string> _touchedBeforeInitialization = new(StringComparer.Ordinal);
    private List<Category> _allCategories = new();
    private List<Category> _categories = new();
    private List<Counterparty> _counterparties = new();
    private Category? _selectedCategory;
    private Counterparty? _selectedCounterparty;
    private OperationType _type = OperationType.Income;
    private DateTime _date = DateTime.Now;
    private DateTime? _dueDate;
    private string _amountText = string.Empty;
    private string _description = string.Empty;
    private decimal _amount;
    private bool _isSaving;
    private bool _isLoading = true;
    private bool _isInitialized;
    private bool _isApplyingInitialization;
    private string? _initializationError;
    private string _snapshot = string.Empty;
    private bool _isQuickCreateOpen;
    private bool _isQuickCreating;
    private string _quickName = string.Empty;
    private CounterpartyType _quickType = CounterpartyType.Client;
    private string? _quickPhone;
    private string? _quickCreateError;

    public DebtEditViewModel(ITransactionService transactionService, ICategoryService categoryService,
        ICounterpartyService counterpartyService, IDialogService dialogService, IToastNotificationService toastService,
        Transaction? existing, int? initialCounterpartyId)
    {
        _transactionService = transactionService;
        _categoryService = categoryService;
        _counterpartyService = counterpartyService;
        _dialogService = dialogService;
        _toastService = toastService;
        _existing = existing;
        _initialCounterpartyId = initialCounterpartyId;
        SaveCommand = new AsyncRelayCommand(() => SaveAsync(false), CanSave);
        SaveAndAddNextCommand = new AsyncRelayCommand(() => SaveAsync(true), () => CanSave() && !IsEditMode);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => !IsSaving && !IsQuickCreating);
        SelectIncomeCommand = new RelayCommand(_ => Type = OperationType.Income, _ => IsContentEnabled);
        SelectExpenseCommand = new RelayCommand(_ => Type = OperationType.Expense, _ => IsContentEnabled);
        ClearDueDateCommand = new RelayCommand(_ => DueDate = null, _ => IsContentEnabled);
        ToggleQuickCreateCommand = new RelayCommand(_ => IsQuickCreateOpen = !IsQuickCreateOpen,
            _ => IsQuickCreateAvailable && IsContentEnabled && !IsQuickCreating);
        CreateCounterpartyCommand = new AsyncRelayCommand(CreateCounterpartyAsync, CanQuickCreate);
        RetryInitializationCommand = new AsyncRelayCommand(RetryInitializationAsync, () => !IsLoading);
        Initialization = InitializeAsync();
    }

    public Task Initialization { get; private set; }
    public bool IsEditMode => _existing != null;
    public string Title => IsEditMode ? "Редактировать долг" : "Новый долг";
    public string SaveButtonText => IsEditMode ? "Сохранить изменения" : "Добавить долг";
    public PaymentType PaymentType => PaymentType.Debt;
    public Transaction? SavedTransaction { get; private set; }
    public Func<Task>? OnSaved { get; set; }
    public Func<Task>? OnSavedKeepOpen { get; set; }
    public Func<Task>? OnCounterpartyCreated { get; set; }
    public Action? OnCancelled { get; set; }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (!SetProperty(ref _isLoading, value)) return;
            NotifyAvailabilityChanged();
        }
    }
    public bool IsInitialized
    {
        get => _isInitialized;
        private set
        {
            if (!SetProperty(ref _isInitialized, value)) return;
            NotifyAvailabilityChanged();
        }
    }
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!SetProperty(ref _isSaving, value)) return;
            NotifyAvailabilityChanged();
        }
    }
    public string? InitializationError
    {
        get => _initializationError;
        private set
        {
            if (SetProperty(ref _initializationError, value)) OnPropertyChanged(nameof(HasInitializationError));
        }
    }
    public bool HasInitializationError => !string.IsNullOrEmpty(InitializationError);
    public bool IsContentEnabled => IsInitialized && !IsLoading && !IsSaving && !IsQuickCreating;

    public OperationType Type
    {
        get => _type;
        set
        {
            if (!SetProperty(ref _type, value)) return;
            MarkTouched(nameof(Type));
            Categories = _allCategories.Where(category => category.Type == value).ToList();
            if (SelectedCategory?.Type != value) SelectedCategory = Categories.FirstOrDefault();
            OnPropertyChanged(nameof(IsIncome));
            OnPropertyChanged(nameof(IsExpense));
            OnPropertyChanged(nameof(DirectionExplanation));
            NotifyDirtyState();
        }
    }
    public bool IsIncome { get => Type == OperationType.Income; set { if (value) Type = OperationType.Income; } }
    public bool IsExpense { get => Type == OperationType.Expense; set { if (value) Type = OperationType.Expense; } }
    public string DirectionExplanation => IsIncome
        ? "Контрагент должен вернуть деньги вам."
        : "Вы должны вернуть деньги контрагенту.";
    public List<Category> Categories { get => _categories; private set => SetProperty(ref _categories, value); }
    public List<Counterparty> Counterparties { get => _counterparties; private set => SetProperty(ref _counterparties, value); }
    public Category? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (!SetProperty(ref _selectedCategory, value)) return;
            MarkTouched(nameof(SelectedCategory));
            ValidateCategory();
            NotifyDirtyState();
        }
    }
    public Counterparty? SelectedCounterparty
    {
        get => _selectedCounterparty;
        set
        {
            if (!SetProperty(ref _selectedCounterparty, value)) return;
            MarkTouched(nameof(SelectedCounterparty));
            ValidateCounterparty();
            NotifyDirtyState();
        }
    }
    public DateTime Date
    {
        get => _date;
        set
        {
            if (!SetProperty(ref _date, value)) return;
            MarkTouched(nameof(Date));
            ValidateDueDate();
            NotifyDirtyState();
        }
    }
    public DateTime? DueDate
    {
        get => _dueDate;
        set
        {
            if (!SetProperty(ref _dueDate, value?.Date)) return;
            MarkTouched(nameof(DueDate));
            ValidateDueDate();
            NotifyDirtyState();
        }
    }
    public string Description
    {
        get => _description;
        set
        {
            if (!SetProperty(ref _description, value)) return;
            MarkTouched(nameof(Description));
            ValidateDescription();
            NotifyDirtyState();
        }
    }
    public string AmountText
    {
        get => _amountText;
        set
        {
            if (!SetProperty(ref _amountText, value)) return;
            MarkTouched(nameof(AmountText));
            decimal.TryParse((value ?? string.Empty).Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out _amount);
            ValidateAmount();
            NotifyDirtyState();
        }
    }
    public decimal Amount => _amount;
    public string AmountError => GetFirstError(nameof(AmountText));
    public string CategoryError => GetFirstError(nameof(SelectedCategory));
    public string CounterpartyError => GetFirstError(nameof(SelectedCounterparty));
    public string DueDateError => GetFirstError(nameof(DueDate));
    public string DescriptionError => GetFirstError(nameof(Description));
    public bool HasUnsavedChanges => Snapshot() != _snapshot;

    public bool IsQuickCreateAvailable => !IsEditMode;
    public bool ShowQuickCreate => IsQuickCreateAvailable && IsQuickCreateOpen;
    public bool IsQuickCreateOpen
    {
        get => _isQuickCreateOpen;
        set
        {
            if (!SetProperty(ref _isQuickCreateOpen, value)) return;
            QuickCreateError = null;
            OnPropertyChanged(nameof(ShowQuickCreate));
        }
    }
    public bool IsQuickCreating
    {
        get => _isQuickCreating;
        private set
        {
            if (!SetProperty(ref _isQuickCreating, value)) return;
            NotifyAvailabilityChanged();
        }
    }
    public string QuickName
    {
        get => _quickName;
        set
        {
            if (SetProperty(ref _quickName, value)) ValidateQuickName();
        }
    }
    public CounterpartyType QuickType { get => _quickType; set => SetProperty(ref _quickType, value); }
    public string? QuickPhone
    {
        get => _quickPhone;
        set
        {
            if (SetProperty(ref _quickPhone, value)) ValidateQuickPhone();
        }
    }
    public IEnumerable<CounterpartyType> AvailableCounterpartyTypes => Enum.GetValues<CounterpartyType>();
    public string QuickNameError => GetFirstError(nameof(QuickName));
    public string QuickPhoneError => GetFirstError(nameof(QuickPhone));
    public string? QuickCreateError
    {
        get => _quickCreateError;
        private set
        {
            if (SetProperty(ref _quickCreateError, value)) OnPropertyChanged(nameof(HasQuickCreateError));
        }
    }
    public bool HasQuickCreateError => !string.IsNullOrEmpty(QuickCreateError);
    public Counterparty? QuickCreatedCounterparty { get; private set; }

    public ICommand SaveCommand { get; }
    public ICommand SaveAndAddNextCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand SelectIncomeCommand { get; }
    public ICommand SelectExpenseCommand { get; }
    public ICommand ClearDueDateCommand { get; }
    public ICommand ToggleQuickCreateCommand { get; }
    public ICommand CreateCounterpartyCommand { get; }
    public ICommand RetryInitializationCommand { get; }

    private async Task InitializeAsync()
    {
        IsLoading = true;
        InitializationError = null;
        try
        {
            var categories = await _categoryService.GetActiveAsync();
            if (_existing != null && categories.All(category => category.Id != _existing.CategoryId))
            {
                var original = await _categoryService.GetByIdAsync(_existing.CategoryId);
                if (original != null) categories.Add(original);
            }
            var counterparties = (await _counterpartyService.GetActiveAsync()).ToList();
            if (_existing?.CounterpartyId is int originalId && counterparties.All(counterparty => counterparty.Id != originalId))
            {
                var original = await _counterpartyService.GetByIdAsync(originalId);
                if (original != null) counterparties.Add(original);
            }

            _isApplyingInitialization = true;
            try
            {
                _allCategories = categories.ToList();
                Categories = _allCategories.Where(category => category.Type == (_existing?.Type ?? Type)).ToList();
                Counterparties = counterparties;
                if (_existing != null)
                {
                    if (!WasTouched(nameof(Type))) Type = _existing.Type;
                    else Categories = _allCategories.Where(category => category.Type == Type).ToList();
                    if (!WasTouched(nameof(Date))) Date = _existing.Date;
                    if (!WasTouched(nameof(DueDate))) DueDate = _existing.DebtDueDate;
                    if (!WasTouched(nameof(AmountText))) AmountText = _existing.Amount.ToString(CultureInfo.CurrentCulture);
                    if (!WasTouched(nameof(Description))) Description = _existing.Description ?? string.Empty;
                    if (!WasTouched(nameof(SelectedCounterparty)))
                        SelectedCounterparty = Counterparties.FirstOrDefault(counterparty => counterparty.Id == _existing.CounterpartyId);
                    if (!WasTouched(nameof(SelectedCategory)))
                        SelectedCategory = Categories.FirstOrDefault(category => category.Id == _existing.CategoryId);
                }
                else
                {
                    Categories = _allCategories.Where(category => category.Type == Type).ToList();
                    if (!WasTouched(nameof(SelectedCategory))) SelectedCategory = Categories.FirstOrDefault();
                    if (!WasTouched(nameof(SelectedCounterparty)))
                        SelectedCounterparty = Counterparties.FirstOrDefault(counterparty => counterparty.Id == _initialCounterpartyId);
                }
            }
            finally
            {
                _isApplyingInitialization = false;
            }
            ClearErrors();
            OnPropertyChanged(nameof(AmountError));
            OnPropertyChanged(nameof(CategoryError));
            OnPropertyChanged(nameof(CounterpartyError));
            OnPropertyChanged(nameof(DueDateError));
            OnPropertyChanged(nameof(DescriptionError));
            _snapshot = Snapshot();
            IsInitialized = true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка инициализации редактора долга {DebtId}", _existing?.Id);
            InitializationError = "Не удалось загрузить данные формы. Попробуйте ещё раз.";
            IsInitialized = false;
        }
        finally
        {
            IsLoading = false;
            RaiseSaveCommandsCanExecuteChanged();
            NotifyDirtyState();
        }
    }

    private async Task RetryInitializationAsync() => await (Initialization = InitializeAsync());

    private string Snapshot() => string.Join('|', Type, SelectedCounterparty?.Id, SelectedCategory?.Id,
        AmountText, Date.Ticks, DueDate?.Ticks, Description);

    private bool CanSave() => IsContentEnabled && !HasErrors && _amount > 0 && SelectedCounterparty != null && SelectedCategory != null;

    private async Task SaveAsync(bool keepOpen)
    {
        if (!IsInitialized || IsSaving) return;
        ValidateAmount();
        ValidateCategory();
        ValidateCounterparty();
        ValidateDescription();
        ValidateDueDate();
        if (HasErrors || SelectedCategory == null || SelectedCounterparty == null) return;
        if (Date.Date > DateTime.Today && !_dialogService.ShowConfirmation(
                $"Дата долга ({Date:dd.MM.yyyy}) ещё не наступила. Сохранить?", "Будущая дата")) return;

        IsSaving = true;
        try
        {
            var transaction = _existing ?? new Transaction { PaymentType = PaymentType.Debt };
            transaction.Type = Type;
            transaction.Date = Date;
            transaction.Amount = _amount;
            transaction.CategoryId = SelectedCategory.Id;
            transaction.CounterpartyId = SelectedCounterparty.Id;
            transaction.DebtDueDate = DueDate;
            transaction.Description = Description;
            transaction.PaymentType = PaymentType.Debt;
            transaction.CreditCardId = null;
            if (IsEditMode) await _transactionService.UpdateAsync(transaction);
            else SavedTransaction = await _transactionService.AddAsync(transaction);
            _toastService.ShowSuccess(IsEditMode ? "Долг сохранён" : "Долг добавлен");
            if (keepOpen)
            {
                if (OnSavedKeepOpen != null) await OnSavedKeepOpen();
                AmountText = string.Empty;
                Description = string.Empty;
                DueDate = null;
                _snapshot = Snapshot();
            }
            else
            {
                _snapshot = Snapshot();
                if (OnSaved != null) await OnSaved();
            }
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            _dialogService.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка сохранения долга {DebtId}", _existing?.Id);
            _dialogService.ShowError("Не удалось сохранить долг. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
        finally
        {
            IsSaving = false;
            RaiseSaveCommandsCanExecuteChanged();
            NotifyDirtyState();
        }
    }

    private bool CanQuickCreate() => IsQuickCreateAvailable && IsContentEnabled && !IsQuickCreating && !string.IsNullOrWhiteSpace(QuickName) && !HasQuickFieldErrors();

    private async Task CreateCounterpartyAsync()
    {
        ValidateQuickName();
        ValidateQuickPhone();
        if (HasQuickFieldErrors() || IsQuickCreating) return;
        IsQuickCreating = true;
        QuickCreateError = null;
        try
        {
            var created = await _counterpartyService.AddAsync(new Counterparty
            {
                Name = QuickName.Trim(),
                Type = QuickType,
                Phone = string.IsNullOrWhiteSpace(QuickPhone) ? null : QuickPhone.Trim(),
                IsActive = true
            });
            var counterparties = (await _counterpartyService.GetActiveAsync()).ToList();
            if (counterparties.All(counterparty => counterparty.Id != created.Id)) counterparties.Add(created);
            Counterparties = counterparties.OrderBy(counterparty => counterparty.Name).ToList();
            QuickCreatedCounterparty = created;
            SelectedCounterparty = Counterparties.First(counterparty => counterparty.Id == created.Id);
            IsQuickCreateOpen = false;
            QuickName = string.Empty;
            QuickPhone = null;
            ClearErrors(nameof(QuickName));
            ClearErrors(nameof(QuickPhone));
            _toastService.ShowSuccess("Контрагент добавлен");
            if (OnCounterpartyCreated != null) await OnCounterpartyCreated();
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            QuickCreateError = ex.Message;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка быстрого создания контрагента");
            QuickCreateError = "Не удалось создать контрагента. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).";
        }
        finally
        {
            IsQuickCreating = false;
        }
    }

    private void Cancel()
    {
        if (IsSaving || IsQuickCreating) return;
        if (!HasUnsavedChanges || _dialogService.ShowConfirmation(
                "Закрыть форму и потерять несохранённые изменения?", "Несохранённые изменения"))
            OnCancelled?.Invoke();
    }

    private void MarkTouched(string propertyName)
    {
        if (IsLoading && !IsInitialized && !_isApplyingInitialization) _touchedBeforeInitialization.Add(propertyName);
    }

    private bool WasTouched(string propertyName) => _touchedBeforeInitialization.Contains(propertyName);

    private void ValidateAmount()
    {
        if (_amount <= 0) SetErrors(nameof(AmountText), new[] { "Сумма должна быть больше 0" });
        else if (_amount > FinancialLimits.MaxAmount) SetErrors(nameof(AmountText), new[] { $"Сумма не может превышать {FinancialLimits.MaxAmount}" });
        else ClearErrors(nameof(AmountText));
        OnPropertyChanged(nameof(AmountError));
        RaiseSaveCommandsCanExecuteChanged();
    }

    private void ValidateCategory()
    {
        if (SelectedCategory == null) SetErrors(nameof(SelectedCategory), new[] { "Выберите категорию" });
        else ClearErrors(nameof(SelectedCategory));
        OnPropertyChanged(nameof(CategoryError));
        RaiseSaveCommandsCanExecuteChanged();
    }

    private void ValidateCounterparty()
    {
        if (SelectedCounterparty == null) SetErrors(nameof(SelectedCounterparty), new[] { "Выберите контрагента" });
        else ClearErrors(nameof(SelectedCounterparty));
        OnPropertyChanged(nameof(CounterpartyError));
        RaiseSaveCommandsCanExecuteChanged();
    }

    private void ValidateDueDate()
    {
        if (DueDate.HasValue && DueDate.Value.Date < Date.Date)
            SetErrors(nameof(DueDate), new[] { "Срок возврата не может быть раньше даты долга" });
        else
            ClearErrors(nameof(DueDate));
        OnPropertyChanged(nameof(DueDateError));
        RaiseSaveCommandsCanExecuteChanged();
    }

    private void ValidateDescription()
    {
        if (Description.Length > 500) SetErrors(nameof(Description), new[] { "Описание не должно превышать 500 символов" });
        else ClearErrors(nameof(Description));
        OnPropertyChanged(nameof(DescriptionError));
        RaiseSaveCommandsCanExecuteChanged();
    }

    private void ValidateQuickName()
    {
        if (string.IsNullOrWhiteSpace(QuickName)) SetErrors(nameof(QuickName), new[] { "Введите название контрагента" });
        else if (QuickName.Length > 150) SetErrors(nameof(QuickName), new[] { "Название не должно превышать 150 символов" });
        else ClearErrors(nameof(QuickName));
        QuickCreateError = null;
        OnPropertyChanged(nameof(QuickNameError));
        (CreateCounterpartyCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void ValidateQuickPhone()
    {
        if ((QuickPhone ?? string.Empty).Length > 20) SetErrors(nameof(QuickPhone), new[] { "Телефон не должен превышать 20 символов" });
        else ClearErrors(nameof(QuickPhone));
        OnPropertyChanged(nameof(QuickPhoneError));
        (CreateCounterpartyCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private bool HasQuickFieldErrors() => GetFirstError(nameof(QuickName)) != null || GetFirstError(nameof(QuickPhone)) != null;

    private void NotifyAvailabilityChanged()
    {
        OnPropertyChanged(nameof(IsContentEnabled));
        RaiseSaveCommandsCanExecuteChanged();
        (CreateCounterpartyCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ToggleQuickCreateCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ClearDueDateCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (SelectIncomeCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (SelectExpenseCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseSaveCommandsCanExecuteChanged()
    {
        (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (SaveAndAddNextCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void NotifyDirtyState() => OnPropertyChanged(nameof(HasUnsavedChanges));
}
