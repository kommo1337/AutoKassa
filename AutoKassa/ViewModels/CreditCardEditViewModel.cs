using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Services;
using System.Globalization;
using System.Windows.Input;

namespace AutoKassa.ViewModels
{
    /// <summary>
    /// ViewModel создания/редактирования кредитной карты
    /// </summary>
    public class CreditCardEditViewModel : ViewModelBase
    {
        private readonly ICreditCardService _creditCardService;
        private readonly IDialogService _dialogService;
        private readonly IToastNotificationService _toastService;

        private CreditCard _card;
        private bool _isEditMode;

        private string _name = string.Empty;
        private string _bankName = string.Empty;
        private string _limitText = "";
        private string _interestRateText = "";
        private string _statementDayText = "";
        private string _paymentDayText = "";
        private string _minimumPaymentPercentText = "";
        private string _initialDebtText = "";
        private bool _isActive = true;

        private bool _isSaving;

        public CreditCardEditViewModel(
            ICreditCardService creditCardService,
            IDialogService dialogService,
            IToastNotificationService toastService)
        {
            _creditCardService = creditCardService;
            _dialogService = dialogService;
            _toastService = toastService;

            SaveCommand = new AsyncRelayCommand(SaveAsync, CanSave);
            CancelCommand = new RelayCommand(_ => OnCancelled?.Invoke());
        }

        #region Свойства

        public bool IsEditMode
        {
            get => _isEditMode;
            set
            {
                if (SetProperty(ref _isEditMode, value))
                    OnPropertyChanged(nameof(Title));
            }
        }

        public string Title => IsEditMode ? "Редактировать карту" : "Новая кредитная карта";

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                    ValidateName();
            }
        }

        public string BankName
        {
            get => _bankName;
            set
            {
                if (SetProperty(ref _bankName, value))
                    ValidateBankName();
            }
        }

        public string LimitText
        {
            get => _limitText;
            set
            {
                if (SetProperty(ref _limitText, value))
                    ValidateLimit();
            }
        }

        public string InterestRateText
        {
            get => _interestRateText;
            set
            {
                if (SetProperty(ref _interestRateText, value))
                    ValidateInterestRate();
            }
        }

        public string StatementDayText
        {
            get => _statementDayText;
            set
            {
                if (SetProperty(ref _statementDayText, value))
                    ValidateStatementDay();
            }
        }

        public string PaymentDayText
        {
            get => _paymentDayText;
            set
            {
                if (SetProperty(ref _paymentDayText, value))
                    ValidatePaymentDay();
            }
        }

        public string MinimumPaymentPercentText
        {
            get => _minimumPaymentPercentText;
            set
            {
                if (SetProperty(ref _minimumPaymentPercentText, value))
                    ValidateMinimumPaymentPercent();
            }
        }

        public string InitialDebtText
        {
            get => _initialDebtText;
            set
            {
                if (SetProperty(ref _initialDebtText, value))
                    ValidateInitialDebt();
            }
        }

        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        public string NameError => GetFirstError(nameof(Name));
        public string BankNameError => GetFirstError(nameof(BankName));
        public string LimitError => GetFirstError(nameof(LimitText));
        public string InterestRateError => GetFirstError(nameof(InterestRateText));
        public string StatementDayError => GetFirstError(nameof(StatementDayText));
        public string PaymentDayError => GetFirstError(nameof(PaymentDayText));
        public string MinimumPaymentPercentError => GetFirstError(nameof(MinimumPaymentPercentText));
        public string InitialDebtError => GetFirstError(nameof(InitialDebtText));

        #endregion

        #region Команды

        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }

        #endregion

        #region События

        public Func<Task>? OnSaved { get; set; }
        public Action? OnCancelled { get; set; }

        #endregion

        #region Методы

        public void InitializeForAdd()
        {
            IsEditMode = false;
            _card = new CreditCard();
            Name = string.Empty;
            BankName = string.Empty;
            LimitText = string.Empty;
            InterestRateText = string.Empty;
            StatementDayText = string.Empty;
            PaymentDayText = string.Empty;
            MinimumPaymentPercentText = string.Empty;
            InitialDebtText = string.Empty;
            IsActive = true;
            ClearErrors();
            ValidateAll();
        }

        public void InitializeForEdit(CreditCard card)
        {
            IsEditMode = true;
            _card = card;
            Name = card.Name;
            BankName = card.BankName ?? string.Empty;
            LimitText = card.Limit.ToString(CultureInfo.InvariantCulture);
            InterestRateText = card.InterestRate?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            StatementDayText = card.StatementDay?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            PaymentDayText = card.PaymentDay?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            MinimumPaymentPercentText = card.MinimumPaymentPercent.ToString(CultureInfo.InvariantCulture);
            InitialDebtText = card.InitialDebt.ToString(CultureInfo.InvariantCulture);
            IsActive = card.IsActive;
            ClearErrors();
            ValidateAll();
        }

        private void ValidateAll()
        {
            ValidateName();
            ValidateBankName();
            ValidateLimit();
            ValidateInterestRate();
            ValidateStatementDay();
            ValidatePaymentDay();
            ValidateMinimumPaymentPercent();
            ValidateInitialDebt();
        }

        private void ValidateName()
        {
            const int MaxNameLength = 100;

            if (string.IsNullOrWhiteSpace(_name))
                SetErrors(nameof(Name), new[] { "Введите название карты" });
            else if (_name.Length > MaxNameLength)
                SetErrors(nameof(Name), new[] { $"Название карты не должно превышать {MaxNameLength} символов" });
            else
                ClearErrors(nameof(Name));
            OnPropertyChanged(nameof(NameError));
        }

        private void ValidateBankName()
        {
            const int MaxBankNameLength = 100;

            if ((_bankName ?? string.Empty).Length > MaxBankNameLength)
                SetErrors(nameof(BankName), new[] { $"Название банка не должно превышать {MaxBankNameLength} символов" });
            else
                ClearErrors(nameof(BankName));
            OnPropertyChanged(nameof(BankNameError));
        }

        private void ValidateLimit()
        {
            if (!TryParsePositiveDecimal(_limitText, out decimal limit) || limit > FinancialLimits.MaxAmount)
                SetErrors(nameof(LimitText), new[] { $"Введите сумму от 0 до {FinancialLimits.MaxAmount}" });
            else
                ClearErrors(nameof(LimitText));
            OnPropertyChanged(nameof(LimitError));
        }

        private void ValidateInterestRate()
        {
            if (!string.IsNullOrWhiteSpace(_interestRateText) && !TryParsePositiveDecimal(_interestRateText, out _))
                SetErrors(nameof(InterestRateText), new[] { "Введите неотрицательное число" });
            else
                ClearErrors(nameof(InterestRateText));
            OnPropertyChanged(nameof(InterestRateError));
        }

        private void ValidateDay(string text, string propertyName, Action notify)
        {
            const int MaxDayInShortestMonth = 28;

            if (string.IsNullOrWhiteSpace(text))
            {
                ClearErrors(propertyName);
            }
            else if (!int.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out int day) || day < 1 || day > MaxDayInShortestMonth)
            {
                SetErrors(propertyName, new[] { $"День должен быть от 1 до {MaxDayInShortestMonth}, чтобы корректно работать во всех месяцах" });
            }
            else
            {
                ClearErrors(propertyName);
            }
            notify();
        }

        private void ValidateStatementDay()
        {
            ValidateDay(_statementDayText, nameof(StatementDayText), () => OnPropertyChanged(nameof(StatementDayError)));
        }

        private void ValidatePaymentDay()
        {
            ValidateDay(_paymentDayText, nameof(PaymentDayText), () => OnPropertyChanged(nameof(PaymentDayError)));
        }

        private void ValidateMinimumPaymentPercent()
        {
            if (!TryParsePositiveDecimal(_minimumPaymentPercentText, out decimal percent) || percent < 0 || percent > 100)
                SetErrors(nameof(MinimumPaymentPercentText), new[] { "Введите процент от 0 до 100" });
            else
                ClearErrors(nameof(MinimumPaymentPercentText));
            OnPropertyChanged(nameof(MinimumPaymentPercentError));
        }

        private void ValidateInitialDebt()
        {
            if (!TryParsePositiveDecimal(_initialDebtText, out decimal initialDebt) || initialDebt > FinancialLimits.MaxAmount)
                SetErrors(nameof(InitialDebtText), new[] { $"Введите сумму от 0 до {FinancialLimits.MaxAmount}" });
            else
                ClearErrors(nameof(InitialDebtText));
            OnPropertyChanged(nameof(InitialDebtError));
        }

        private static bool TryParsePositiveDecimal(string text, out decimal value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var normalized = text.Replace(',', '.');
            if (!decimal.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsed))
                return false;

            value = parsed;
            return parsed >= 0;
        }

        private bool CanSave() => !_isSaving && !HasErrors;

        private async Task SaveAsync()
        {
            if (_isSaving) return;

            ValidateAll();
            if (HasErrors) return;

            _isSaving = true;
            (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();

            try
            {
                TryParsePositiveDecimal(_limitText, out decimal limit);
                TryParsePositiveDecimal(_initialDebtText, out decimal initialDebt);
                TryParsePositiveDecimal(_minimumPaymentPercentText, out decimal minimumPaymentPercent);

                decimal? interestRate = string.IsNullOrWhiteSpace(_interestRateText)
                    ? null
                    : (TryParsePositiveDecimal(_interestRateText, out decimal ir) ? ir : null);

                int? statementDay = string.IsNullOrWhiteSpace(_statementDayText)
                    ? null
                    : (int.TryParse(_statementDayText, NumberStyles.Any, CultureInfo.InvariantCulture, out int sd) ? sd : null);

                int? paymentDay = string.IsNullOrWhiteSpace(_paymentDayText)
                    ? null
                    : (int.TryParse(_paymentDayText, NumberStyles.Any, CultureInfo.InvariantCulture, out int pd) ? pd : null);

                if (IsEditMode)
                {
                    _card.Name = _name.Trim();
                    _card.BankName = string.IsNullOrWhiteSpace(_bankName) ? null : _bankName.Trim();
                    _card.Limit = limit;
                    _card.InterestRate = interestRate;
                    _card.StatementDay = statementDay;
                    _card.PaymentDay = paymentDay;
                    _card.MinimumPaymentPercent = minimumPaymentPercent;
                    _card.InitialDebt = initialDebt;
                    _card.IsActive = _isActive;

                    await _creditCardService.UpdateAsync(_card);
                    _toastService.ShowSuccess("Карта сохранена");
                }
                else
                {
                    var card = new CreditCard
                    {
                        Name = _name.Trim(),
                        BankName = string.IsNullOrWhiteSpace(_bankName) ? null : _bankName.Trim(),
                        Limit = limit,
                        InterestRate = interestRate,
                        StatementDay = statementDay,
                        PaymentDay = paymentDay,
                        MinimumPaymentPercent = minimumPaymentPercent,
                        InitialDebt = initialDebt,
                        IsActive = _isActive
                    };

                    await _creditCardService.CreateAsync(card);
                    _toastService.ShowSuccess("Карта добавлена");
                }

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
                Serilog.Log.Error(ex, "Ошибка сохранения кредитной карты");
                _dialogService.ShowError("Не удалось сохранить карту. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
            finally
            {
                _isSaving = false;
                (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        #endregion
    }
}
