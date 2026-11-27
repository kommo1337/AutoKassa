using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using System.Globalization;
using System.Windows.Input;

namespace AutoKassa.ViewModels
{
    public class TransactionEditViewModel : ViewModelBase
    {
        private readonly ITransactionService _transactionService;
        private readonly ICategoryService _categoryService;
        private readonly ICreditCardService _creditCardService;
        private readonly ICounterpartyService _counterpartyService;
        private readonly IDialogService _dialogService;
        private readonly IDataChangeService _dataChangeService;

        private Transaction _transaction;
        private bool _isEditMode;
        private DateTime _date;
        private decimal _amount;
        private string _amountText = "";
        private OperationType _type;
        private Category _selectedCategory;
        private string _description = string.Empty;
        private List<Category> _categories = new List<Category>();
        private List<Category> _allCategories = new List<Category>();
        private int? _defaultIncomeCategoryId;
        private int? _defaultExpenseCategoryId;
        private bool _isInitialized;
        private bool _isRepayment;
        private bool _hasAttemptedSave;
        private PaymentType _selectedPaymentType = PaymentType.Cash;
        private bool _showAllCategories;
        private List<CreditCard> _availableCreditCards = new();
        private CreditCard? _selectedCreditCard;
        private List<Counterparty> _availableCounterparties = new();
        private Counterparty? _selectedCounterparty;

        public CalculatorViewModel Calculator { get; }

        /// <summary>
        /// Последняя сохранённая транзакция (для оптимистичного обновления UI).
        /// </summary>
        public Transaction? SavedTransaction { get; private set; }

        private readonly ISettingsService _settingsService;
        private readonly IToastNotificationService _toastService;

        // Category manager
        private bool _isCategoryManagerOpen;
        private CategoryManagerViewModel _categoryManagerViewModel;

        // Snapshot to detect unsaved changes
        private string _initialAmountText = "";
        private OperationType _initialType;
        private int? _initialCategoryId;
        private string _initialDescription = "";
        private PaymentType _initialPaymentType = PaymentType.Cash;
        private int? _initialCreditCardId;
        private int? _initialCounterpartyId;
        private DateTime _initialDate;

        public TransactionEditViewModel(
            ITransactionService transactionService,
            ICategoryService categoryService,
            ICreditCardService creditCardService,
            ICounterpartyService counterpartyService,
            IDialogService dialogService,
            ISettingsService settingsService,
            IToastNotificationService toastService,
            IDataChangeService dataChangeService = null)
        {
            _transactionService = transactionService;
            _categoryService = categoryService;
            _creditCardService = creditCardService;
            _counterpartyService = counterpartyService;
            _dialogService = dialogService;
            _settingsService = settingsService;
            _toastService = toastService;
            _dataChangeService = dataChangeService;
            if (_dataChangeService != null)
                _dataChangeService.DataChanged += OnDataChanged;

            SaveCommand = new AsyncRelayCommand(SaveAsync, CanSave);
            SaveAndAddNextCommand = new AsyncRelayCommand(SaveAndAddNextAsync, () => CanSave() && !IsEditMode);
            CancelCommand = new RelayCommand(_ => Cancel());
            SelectCashCommand = new RelayCommand(_ => SelectedPaymentType = PaymentType.Cash);
            SelectNonCashCommand = new RelayCommand(_ => SelectedPaymentType = PaymentType.NonCash);
            SelectCreditCardPaymentCommand = new RelayCommand(_ => SelectedPaymentType = PaymentType.CreditCard);
            SelectDebtCommand = new RelayCommand(_ => SelectedPaymentType = PaymentType.Debt);
            SelectCreditCardCommand = new RelayCommand(p => { if (p is CreditCard c) SelectedCreditCard = c; });
            SelectCounterpartyCommand = new RelayCommand(p => { if (p is Counterparty c) SelectedCounterparty = c; });
            SelectExpenseTypeCommand = new RelayCommand(_ => Type = OperationType.Expense);
            SelectIncomeTypeCommand = new RelayCommand(_ => Type = OperationType.Income);
            ToggleShowAllCategoriesCommand = new RelayCommand(_ => ShowAllCategories = !ShowAllCategories);
            SelectCategoryCommand = new RelayCommand(p => { if (p is Category c) SelectedCategory = c; });

            Calculator = new CalculatorViewModel { OnResult = result => AmountText = result };
            OpenCategoryManagerCommand = new RelayCommand(_ => OpenCategoryManager());

            Date = DateTime.Now;
            _type = _settingsService.GetDefaultOperationType();

            RunAsync(InitializeAsync);
        }

        private async System.Threading.Tasks.Task InitializeAsync()
        {
            await LoadCategoriesAsync();
            await LoadCreditCardsAsync();
            await LoadCounterpartiesAsync();
            _isInitialized = true;
        }

        private void OnDataChanged()
        {
            if (_isInitialized)
                RunAsync(RefreshReferenceDataAsync);
        }

        private async System.Threading.Tasks.Task RefreshReferenceDataAsync()
        {
            await LoadCategoriesAsync(preserveSelection: true);
            await LoadCreditCardsAsync(preserveSelection: true);
            await LoadCounterpartiesAsync(preserveSelection: true);
        }

        #region Properties

        public bool IsEditMode
        {
            get => _isEditMode;
            set
            {
                if (SetProperty(ref _isEditMode, value))
                {
                    OnPropertyChanged(nameof(Title));
                    OnPropertyChanged(nameof(SaveButtonText));
                }
            }
        }

        public string Title => IsEditMode ? "Редактировать операцию" : "Новая операция";

        public string SaveButtonText
        {
            get
            {
                if (IsEditMode) return "Сохранить изменения";
                return IsIncome ? "Добавить доход" : "Добавить расход";
            }
        }

        public DateTime Date
        {
            get => _date;
            set
            {
                if (SetProperty(ref _date, value))
                    OnPropertyChanged(nameof(TodayLabel));
            }
        }

        public string TodayLabel => Date.Date == DateTime.Today ? "(сегодня)" : "";

        public string AmountText
        {
            get => _amountText;
            set
            {
                if (SetProperty(ref _amountText, value))
                {
                    var normalized = (value ?? "").Replace(',', '.');
                    _amount = decimal.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal d) ? d : 0;

                    if (!string.IsNullOrEmpty(value))
                        ValidateAmount();
                    else
                    {
                        ClearErrors(nameof(Amount));
                        OnPropertyChanged(nameof(AmountError));
                    }
                }
            }
        }

        public decimal Amount => _amount;

        public OperationType Type
        {
            get => _type;
            set
            {
                if (SetProperty(ref _type, value))
                {
                    // Категории обоих типов уже загружены — фильтруем в памяти, без запроса к БД
                    if (_isInitialized)
                        ApplyCategoryFilter();
                    OnPropertyChanged(nameof(IsIncome));
                    OnPropertyChanged(nameof(IsExpense));
                    OnPropertyChanged(nameof(SaveButtonText));
                }
            }
        }

        public Category SelectedCategory
        {
            get => _selectedCategory;
            set
            {
                if (SetProperty(ref _selectedCategory, value))
                {
                    ValidateCategory();
                    OnPropertyChanged(nameof(IsRepaymentCategory));
                    OnPropertyChanged(nameof(ShowCreditCardSelector));
                    ValidateCreditCard();
                }
            }
        }

        public string Description
        {
            get => _description;
            set
            {
                if (SetProperty(ref _description, value))
                    ValidateDescription();
            }
        }

        public List<Category> Categories
        {
            get => _categories;
            set
            {
                if (SetProperty(ref _categories, value))
                {
                    OnPropertyChanged(nameof(VisibleCategories));
                    OnPropertyChanged(nameof(HasMoreCategories));
                    OnPropertyChanged(nameof(ShowMoreLabel));
                }
            }
        }

        public bool ShowAllCategories
        {
            get => _showAllCategories;
            set
            {
                if (SetProperty(ref _showAllCategories, value))
                {
                    OnPropertyChanged(nameof(VisibleCategories));
                    OnPropertyChanged(nameof(ShowMoreLabel));
                }
            }
        }

        public List<Category> VisibleCategories =>
            ShowAllCategories ? Categories : Categories.Take(4).ToList();

        public bool HasMoreCategories => Categories.Count > 4;

        public string ShowMoreLabel => ShowAllCategories
            ? "Свернуть"
            : "Ещё ▾";

        public string AmountError => GetFirstError(nameof(Amount));

        public string CreditCardError => GetFirstError(nameof(SelectedCreditCard));

        public string DescriptionError => GetFirstError(nameof(Description));

        public bool IsRepayment
        {
            get => _isRepayment;
            private set
            {
                if (SetProperty(ref _isRepayment, value))
                {
                    (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                    (SaveAndAddNextCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                    OnPropertyChanged(nameof(RepaymentWarning));
                }
            }
        }

        public string RepaymentWarning => IsRepayment
            ? "Редактирование операции-погашения запрещено"
            : string.Empty;

        public bool IsIncome
        {
            get => Type == OperationType.Income;
            set { if (value) Type = OperationType.Income; }
        }

        public bool IsExpense
        {
            get => Type == OperationType.Expense;
            set { if (value) Type = OperationType.Expense; }
        }

        public PaymentType SelectedPaymentType
        {
            get => _selectedPaymentType;
            set
            {
                if (SetProperty(ref _selectedPaymentType, value))
                {
                    OnPropertyChanged(nameof(IsCash));
                    OnPropertyChanged(nameof(IsNonCash));
                    OnPropertyChanged(nameof(IsCreditCard));
                    OnPropertyChanged(nameof(IsDebt));
                    OnPropertyChanged(nameof(ShowCreditCardSelector));

                    if (_selectedPaymentType == PaymentType.CreditCard)
                    {
                        SelectedCounterparty = null;
                        if (_selectedCreditCard == null && _availableCreditCards.Count == 1)
                            SelectedCreditCard = _availableCreditCards[0];
                    }
                    else if (_selectedPaymentType == PaymentType.Debt)
                    {
                        SelectedCreditCard = null;
                        if (_selectedCounterparty == null && _availableCounterparties.Count == 1)
                            SelectedCounterparty = _availableCounterparties[0];
                    }
                    else
                    {
                        if (!IsRepaymentCategory)
                            SelectedCreditCard = null;
                        SelectedCounterparty = null;
                    }
                }
            }
        }

        public bool IsCash
        {
            get => SelectedPaymentType == PaymentType.Cash;
            set { if (value) SelectedPaymentType = PaymentType.Cash; }
        }

        public bool IsNonCash
        {
            get => SelectedPaymentType == PaymentType.NonCash;
            set { if (value) SelectedPaymentType = PaymentType.NonCash; }
        }

        public bool IsCreditCard
        {
            get => SelectedPaymentType == PaymentType.CreditCard;
            set { if (value) SelectedPaymentType = PaymentType.CreditCard; }
        }

        public bool IsDebt
        {
            get => SelectedPaymentType == PaymentType.Debt;
            set { if (value) SelectedPaymentType = PaymentType.Debt; }
        }

        /// <summary>
        /// Выбрана ли категория "Погашение кредита"
        /// </summary>
        public bool IsRepaymentCategory => _selectedCategory?.Name == CreditCardService.RepaymentCategoryName;

        /// <summary>
        /// Показывать ли выбор кредитной карты (для оплаты кредиткой или погашения)
        /// </summary>
        public bool ShowCreditCardSelector => IsCreditCard || IsRepaymentCategory;

        public List<CreditCard> AvailableCreditCards
        {
            get => _availableCreditCards;
            set
            {
                if (SetProperty(ref _availableCreditCards, value))
                    OnPropertyChanged(nameof(HasAvailableCreditCards));
            }
        }

        public bool HasAvailableCreditCards => _availableCreditCards.Count > 0;

        public CreditCard? SelectedCreditCard
        {
            get => _selectedCreditCard;
            set
            {
                if (SetProperty(ref _selectedCreditCard, value))
                    ValidateCreditCard();
            }
        }

        public List<Counterparty> AvailableCounterparties
        {
            get => _availableCounterparties;
            set
            {
                if (SetProperty(ref _availableCounterparties, value))
                    OnPropertyChanged(nameof(HasAvailableCounterparties));
            }
        }

        public bool HasAvailableCounterparties => _availableCounterparties.Count > 0;

        public Counterparty? SelectedCounterparty
        {
            get => _selectedCounterparty;
            set
            {
                if (SetProperty(ref _selectedCounterparty, value))
                    ValidateCounterparty();
            }
        }

        public bool IsCategoryManagerOpen
        {
            get => _isCategoryManagerOpen;
            set => SetProperty(ref _isCategoryManagerOpen, value);
        }

        public CategoryManagerViewModel CategoryManagerViewModel
        {
            get => _categoryManagerViewModel;
            set => SetProperty(ref _categoryManagerViewModel, value);
        }

        #endregion

        #region Commands

        public ICommand SaveCommand { get; }
        public ICommand SaveAndAddNextCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand SelectCashCommand { get; }
        public ICommand SelectNonCashCommand { get; }
        public ICommand SelectCreditCardPaymentCommand { get; }
        public ICommand SelectDebtCommand { get; }
        public ICommand SelectCreditCardCommand { get; }
        public ICommand SelectCounterpartyCommand { get; }
        public ICommand SelectExpenseTypeCommand { get; }
        public ICommand SelectIncomeTypeCommand { get; }
        public ICommand ToggleShowAllCategoriesCommand { get; }
        public ICommand SelectCategoryCommand { get; }
        public ICommand OpenCategoryManagerCommand { get; }

        #endregion

        #region Methods

        public void InitializeForAdd()
        {
            IsEditMode = false;
            IsRepayment = false;
            Date = DateTime.Now;
            _amount = 0;
            _amountText = "";
            OnPropertyChanged(nameof(AmountText));
            ClearErrors(nameof(Amount));
            OnPropertyChanged(nameof(AmountError));
            Type = _settingsService.GetDefaultOperationType();
            Description = string.Empty;
            var defaultPaymentType = (PaymentType)_settingsService.GetSettings().DefaultPaymentType;
            SelectedPaymentType = defaultPaymentType is PaymentType.Cash or PaymentType.NonCash ? defaultPaymentType : PaymentType.Cash;
            SelectedCreditCard = null;
            SelectedCounterparty = null;
            ShowAllCategories = false;
            Calculator.Clear();
            Calculator.IsOpen = false;
            _hasAttemptedSave = false;
            ValidateCategory();
            ValidateCreditCard();
            CaptureSnapshot();
        }

        public void InitializeForEdit(Transaction transaction)
        {
            IsEditMode = true;
            _transaction = transaction;

            Date = transaction.Date;
            AmountText = transaction.Amount.ToString(CultureInfo.InvariantCulture);
            Type = transaction.Type;
            Description = transaction.Description;
            SelectedPaymentType = transaction.PaymentType;
            SelectedCreditCard = null;
            SelectedCounterparty = null;
            ShowAllCategories = false;
            Calculator.Clear();
            Calculator.IsOpen = false;
            _hasAttemptedSave = false;

            RunAsync(async () =>
            {
                await LoadCategoriesAsync();
                await LoadCreditCardsAsync();
                await LoadCounterpartiesAsync();

                if (Categories != null && Categories.Count > 0)
                    SelectedCategory = Categories.FirstOrDefault(c => c.Id == transaction.CategoryId);

                if (_availableCreditCards.Count > 0 && transaction.CreditCardId.HasValue)
                    SelectedCreditCard = _availableCreditCards.FirstOrDefault(c => c.Id == transaction.CreditCardId.Value);

                if (_availableCounterparties.Count > 0 && transaction.CounterpartyId.HasValue)
                    SelectedCounterparty = _availableCounterparties.FirstOrDefault(c => c.Id == transaction.CounterpartyId.Value);

                IsRepayment = await _transactionService.IsRepaymentTransactionAsync(transaction.Id);

                CaptureSnapshot();
            });
        }

        private void CaptureSnapshot()
        {
            _initialAmountText = _amountText ?? "";
            _initialType = _type;
            _initialCategoryId = _selectedCategory?.Id;
            _initialDescription = _description ?? "";
            _initialPaymentType = _selectedPaymentType;
            _initialCreditCardId = _selectedCreditCard?.Id;
            _initialCounterpartyId = _selectedCounterparty?.Id;
            _initialDate = _date;
        }

        public bool HasUnsavedChanges =>
            (_amountText ?? "") != _initialAmountText
            || _type != _initialType
            || (_selectedCategory?.Id) != _initialCategoryId
            || (_description ?? "") != _initialDescription
            || _selectedPaymentType != _initialPaymentType
            || (_selectedCreditCard?.Id) != _initialCreditCardId
            || (_selectedCounterparty?.Id) != _initialCounterpartyId
            || _date != _initialDate;

        private async System.Threading.Tasks.Task LoadCategoriesAsync(bool preserveSelection = false)
        {
            try
            {
                var selectedId = preserveSelection ? SelectedCategory?.Id : null;
                var categories = (await _categoryService.GetActiveAsync()) ?? new List<Category>();
                if (IsEditMode && _transaction != null && categories.All(c => c.Id != _transaction.CategoryId))
                {
                    var original = await _categoryService.GetByIdAsync(_transaction.CategoryId);
                    if (original != null)
                        categories.Add(original);
                }
                _allCategories = categories;

                var settings = await _settingsService.GetSettingsAsync();
                _defaultIncomeCategoryId = settings.DefaultIncomeCategoryId;
                _defaultExpenseCategoryId = settings.DefaultExpenseCategoryId;

                if (preserveSelection)
                {
                    SelectedCategory = null;
                    ApplyCategoryFilter(allowDefault: false);
                    SelectedCategory = Categories.FirstOrDefault(c => c.Id == selectedId);
                }
                else
                {
                    ApplyCategoryFilter();
                }
            }
            catch (Exception ex)
            {
                _allCategories = new List<Category>();
                Categories = new List<Category>();
                SelectedCategory = null;
                Serilog.Log.Error(ex, "Ошибка загрузки категорий");
                _dialogService.ShowError("Не удалось загрузить категории. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
        }

        /// <summary>
        /// Фильтрует уже загруженные категории по текущему типу операции в памяти.
        /// </summary>
        private void ApplyCategoryFilter(bool allowDefault = true)
        {
            Categories = _allCategories.Where(c => c.Type == Type).ToList();

            if (SelectedCategory == null || SelectedCategory.Type != Type)
            {
                SelectedCategory = null;
                if (allowDefault)
                {
                    var defaultCategoryId = Type == OperationType.Income
                        ? _defaultIncomeCategoryId
                        : _defaultExpenseCategoryId;

                    if (defaultCategoryId.HasValue)
                        SelectedCategory = Categories.FirstOrDefault(c => c.Id == defaultCategoryId.Value);
                    if (SelectedCategory == null)
                        SelectedCategory = Categories.FirstOrDefault();
                }
            }

            ValidateCategory();
        }

        private async System.Threading.Tasks.Task LoadCreditCardsAsync(bool preserveSelection = false)
        {
            try
            {
                var selectedId = preserveSelection ? SelectedCreditCard?.Id : null;
                var cards = await _creditCardService.GetAllAsync();
                AvailableCreditCards = cards.Where(c => c.IsActive).ToList();

                if (preserveSelection)
                    SelectedCreditCard = AvailableCreditCards.FirstOrDefault(c => c.Id == selectedId);
                else if (_selectedPaymentType == PaymentType.CreditCard && _selectedCreditCard == null && _availableCreditCards.Count == 1)
                    SelectedCreditCard = _availableCreditCards[0];

                ValidateCreditCard();
            }
            catch (Exception ex)
            {
                AvailableCreditCards = new List<CreditCard>();
                SelectedCreditCard = null;
                Serilog.Log.Error(ex, "Ошибка загрузки кредитных карт");
                _dialogService.ShowError("Не удалось загрузить кредитные карты. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
        }

        private async System.Threading.Tasks.Task LoadCounterpartiesAsync(bool preserveSelection = false)
        {
            try
            {
                var selectedId = preserveSelection ? SelectedCounterparty?.Id : null;
                var counterparties = (await _counterpartyService.GetActiveAsync()).ToList();
                if (IsEditMode && _transaction?.CounterpartyId is int originalId && counterparties.All(c => c.Id != originalId))
                {
                    var original = await _counterpartyService.GetByIdAsync(originalId);
                    if (original != null)
                        counterparties.Add(original);
                }
                AvailableCounterparties = counterparties;

                if (preserveSelection)
                    SelectedCounterparty = AvailableCounterparties.FirstOrDefault(c => c.Id == selectedId);
                else if (_selectedPaymentType == PaymentType.Debt && _selectedCounterparty == null && _availableCounterparties.Count == 1)
                    SelectedCounterparty = _availableCounterparties[0];

                ValidateCounterparty();
            }
            catch (Exception ex)
            {
                AvailableCounterparties = new List<Counterparty>();
                SelectedCounterparty = null;
                Serilog.Log.Error(ex, "Ошибка загрузки контрагентов");
                _dialogService.ShowError("Не удалось загрузить контрагентов. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
        }

        private void OpenCategoryManager()
        {
            var vm = new CategoryManagerViewModel(_categoryService, _toastService);
            vm.OnClosed = async () =>
            {
                IsCategoryManagerOpen = false;
                (CategoryManagerViewModel as IDisposable)?.Dispose();
                CategoryManagerViewModel = null;
                await LoadCategoriesAsync();
            };
            CategoryManagerViewModel = vm;
            IsCategoryManagerOpen = true;
            RunAsync(vm.LoadAsync);
        }

        private void ValidateAmount()
        {
            if (_amount <= 0)
                SetErrors(nameof(Amount), new[] { "Сумма должна быть больше 0" });
            else if (_amount > FinancialLimits.MaxAmount)
                SetErrors(nameof(Amount), new[] { "Сумма слишком большая" });
            else
                ClearErrors(nameof(Amount));

            OnPropertyChanged(nameof(AmountError));
        }

        private void ValidateCategory()
        {
            if (SelectedCategory == null)
                SetErrors(nameof(SelectedCategory), new[] { "Выберите категорию" });
            else
                ClearErrors(nameof(SelectedCategory));
        }

        private void ValidateCreditCard()
        {
            bool needsCard = _selectedPaymentType == PaymentType.CreditCard || IsRepaymentCategory;
            bool showError = needsCard && _selectedCreditCard == null;

            // Для категории "Погашение кредита" не показываем ошибку до попытки сохранения,
            // чтобы не раздражать пользователя красной обводкой сразу при выборе категории.
            if (IsRepaymentCategory && !_hasAttemptedSave)
                showError = false;

            if (showError)
                SetErrors(nameof(SelectedCreditCard), new[] { "Выберите кредитную карту" });
            else
                ClearErrors(nameof(SelectedCreditCard));

            OnPropertyChanged(nameof(CreditCardError));
        }

        private void ValidateCounterparty()
        {
            if (_selectedPaymentType == PaymentType.Debt && _selectedCounterparty == null)
                SetErrors(nameof(SelectedCounterparty), new[] { "Выберите контрагента" });
            else
                ClearErrors(nameof(SelectedCounterparty));
        }

        private void ValidateDescription()
        {
            const int MaxDescriptionLength = 500;

            if ((_description ?? string.Empty).Length > MaxDescriptionLength)
                SetErrors(nameof(Description), new[] { $"Описание не должно превышать {MaxDescriptionLength} символов" });
            else
                ClearErrors(nameof(Description));

            OnPropertyChanged(nameof(DescriptionError));
        }

        private bool _isSaving;

        private bool CanSave() => !_isSaving && !HasErrors && !string.IsNullOrEmpty(_amountText) && !IsRepayment;

        /// <summary>
        /// Запрашивает подтверждение, если дата операции ещё не наступила.
        /// Защита от ошибочного выбора месяца в календаре при вводе операций задним числом:
        /// такая операция сохраняется молча, а в своё число «появляется из ниоткуда».
        /// </summary>
        private bool ConfirmFutureDate()
        {
            if (Date.Date <= DateTime.Today)
                return true;

            return _dialogService.ShowConfirmation(
                $"Дата операции ({Date:dd.MM.yyyy}) ещё не наступила.\nСохранить операцию с будущей датой?",
                "Будущая дата");
        }

        private async System.Threading.Tasks.Task SaveAsync()
        {
            if (_isSaving) return;

            _hasAttemptedSave = true;
            ValidateAmount();
            ValidateCategory();
            ValidateCreditCard();
            ValidateCounterparty();
            ValidateDescription();

            await RefreshReferenceDataAsync();
            if (HasErrors) return;

            if (!ConfirmFutureDate()) return;

            _isSaving = true;
            (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (SaveAndAddNextCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();

            try
            {
                if (IsEditMode)
                {
                    _transaction.Date = Date;
                    _transaction.Amount = Amount;
                    _transaction.Type = Type;
                    _transaction.CategoryId = SelectedCategory.Id;
                    _transaction.Description = Description;
                    _transaction.PaymentType = SelectedPaymentType;
                    _transaction.CreditCardId = SelectedCreditCard?.Id;
                    _transaction.CounterpartyId = SelectedCounterparty?.Id;

                    await _transactionService.UpdateAsync(_transaction);
                }
                else
                {
                    var transaction = new Transaction
                    {
                        Date = Date,
                        Amount = Amount,
                        Type = Type,
                        CategoryId = SelectedCategory.Id,
                        Description = Description,
                        PaymentType = SelectedPaymentType,
                        CreditCardId = SelectedCreditCard?.Id,
                        CounterpartyId = SelectedCounterparty?.Id
                    };

                    await _transactionService.AddAsync(transaction);
                    SavedTransaction = transaction;
                }

                _toastService.ShowSuccess(IsEditMode ? "Операция сохранена" : "Операция добавлена");

                if (OnSaved != null)
                    await OnSaved();
            }
            catch (InvalidOperationException ex)
            {
                // Бизнес-правило из сервиса — текст уже понятен пользователю
                _dialogService.ShowError(ex.Message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ошибка сохранения операции");
                _dialogService.ShowError("Не удалось сохранить операцию. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
            finally
            {
                _isSaving = false;
                (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                (SaveAndAddNextCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        private async System.Threading.Tasks.Task SaveAndAddNextAsync()
        {
            if (_isSaving) return;

            _hasAttemptedSave = true;
            ValidateAmount();
            ValidateCategory();
            ValidateCreditCard();
            ValidateCounterparty();
            ValidateDescription();

            await RefreshReferenceDataAsync();
            if (HasErrors) return;

            if (!ConfirmFutureDate()) return;

            _isSaving = true;
            (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (SaveAndAddNextCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();

            try
            {
                var transaction = new Transaction
                {
                    Date = Date,
                    Amount = Amount,
                    Type = Type,
                    CategoryId = SelectedCategory.Id,
                    Description = Description,
                    PaymentType = SelectedPaymentType,
                    CreditCardId = SelectedCreditCard?.Id,
                    CounterpartyId = SelectedCounterparty?.Id
                };

                await _transactionService.AddAsync(transaction);

                _toastService.ShowSuccess("Операция добавлена");

                if (OnSavedKeepOpen != null)
                    await OnSavedKeepOpen();

                // Сброс полей для следующей операции
                _amount = 0;
                AmountText = "";
                Description = string.Empty;
                ClearErrors(nameof(Amount));
                OnPropertyChanged(nameof(AmountError));
                Calculator.Clear();
                Calculator.IsOpen = false;
                _hasAttemptedSave = false;
                ValidateCreditCard();
                CaptureSnapshot();

                RequestFocusAmount?.Invoke();
            }
            catch (InvalidOperationException ex)
            {
                // Бизнес-правило из сервиса — текст уже понятен пользователю
                _dialogService.ShowError(ex.Message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ошибка сохранения операции");
                _dialogService.ShowError("Не удалось сохранить операцию. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
            finally
            {
                _isSaving = false;
                (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                (SaveAndAddNextCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        private System.Windows.Threading.DispatcherTimer _cancelToastTimer;
        private bool _isCancelToastVisible;
        public bool IsCancelToastVisible
        {
            get => _isCancelToastVisible;
            set => SetProperty(ref _isCancelToastVisible, value);
        }

        public ICommand ConfirmCancelCommand => new RelayCommand(_ =>
        {
            HideCancelToast();
            OnCancelled?.Invoke();
        });

        public ICommand DismissCancelToastCommand => new RelayCommand(_ => HideCancelToast());

        private void OnCancelToastTick(object sender, EventArgs e) => HideCancelToast();

        private void HideCancelToast()
        {
            IsCancelToastVisible = false;
            _cancelToastTimer?.Stop();
        }

        private void ShowCancelToast()
        {
            IsCancelToastVisible = true;

            if (_cancelToastTimer == null)
            {
                _cancelToastTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(5)
                };
                _cancelToastTimer.Tick += OnCancelToastTick;
            }
            _cancelToastTimer.Stop();
            _cancelToastTimer.Start();
        }

        protected override void OnDispose()
        {
            if (_dataChangeService != null)
                _dataChangeService.DataChanged -= OnDataChanged;
            if (_cancelToastTimer != null)
            {
                _cancelToastTimer.Stop();
                _cancelToastTimer.Tick -= OnCancelToastTick;
                _cancelToastTimer = null;
            }
            base.OnDispose();
        }

        private void Cancel()
        {
            if (!HasUnsavedChanges)
            {
                OnCancelled?.Invoke();
                return;
            }
            ShowCancelToast();
        }

        #endregion

        #region Events

        public Func<Task>? OnSaved { get; set; }
        public Func<Task>? OnSavedKeepOpen { get; set; }
        public Action? OnCancelled { get; set; }

        public event Action RequestFocusAmount;

        #endregion
    }
}
