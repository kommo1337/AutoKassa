using System.Globalization;
using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;
using AutoKassa.Services;

namespace AutoKassa.ViewModels;

public sealed class DebtRepaymentViewModel : ViewModelBase
{
    private readonly IDebtService _debtService;
    private readonly IDialogService _dialogService;
    private readonly IToastNotificationService _toastService;
    private readonly IDataChangeService _dataChangeService;
    private DebtItem _debt = null!;
    private string _amountText = string.Empty;
    private decimal _amount;
    private PaymentType _paymentType = PaymentType.Cash;
    private DateTime _date = DateTime.Now;
    private string? _description;
    private bool _isSaving;
    private string _snapshot = string.Empty;

    public DebtRepaymentViewModel(IDebtService debtService, IDialogService dialogService,
        IToastNotificationService toastService, IDataChangeService dataChangeService)
    {
        _debtService = debtService;
        _dialogService = dialogService;
        _toastService = toastService;
        _dataChangeService = dataChangeService;
        RepayCommand = new AsyncRelayCommand(RepayAsync, CanRepay);
        PayFullAmountCommand = new RelayCommand(_ => SetFullAmount(), _ => _debt != null && !IsSaving);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => !IsSaving);
    }

    public DebtItem Debt
    {
        get => _debt;
        private set
        {
            if (!SetProperty(ref _debt, value)) return;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(DirectionText));
            OnPropertyChanged(nameof(RemainingAfterPayment));
            OnPropertyChanged(nameof(RemainingAfterPaymentText));
        }
    }
    public string Title => $"Погашение долга: {Debt.CounterpartyName}";
    public string DirectionText => Debt.Direction == OperationType.Income ? "Нам должны" : "Мы должны";
    public string AmountText
    {
        get => _amountText;
        set
        {
            if (!SetProperty(ref _amountText, value)) return;
            var normalized = (value ?? string.Empty)
                .Replace(" ", string.Empty)
                .Replace("\u00A0", string.Empty)
                .Replace("\u202F", string.Empty)
                .Replace(',', '.');
            decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out _amount);
            OnPropertyChanged(nameof(Amount));
            ValidateAmount();
            NotifyCalculatedProperties();
            NotifyDirtyState();
        }
    }
    public decimal Amount => _amount;
    public decimal RemainingAfterPayment => Math.Max(0, Debt.RemainingAmount - Amount);
    public string RemainingAfterPaymentText => $"Останется после погашения: {RemainingAfterPayment:N2} ₽";
    public string RepayButtonText => $"Погасить {Amount:N2} ₽";
    public PaymentType PaymentType
    {
        get => _paymentType;
        set
        {
            if (value is not (PaymentType.Cash or PaymentType.NonCash)) return;
            if (SetProperty(ref _paymentType, value)) NotifyDirtyState();
        }
    }
    public DateTime Date
    {
        get => _date;
        set
        {
            if (!SetProperty(ref _date, value)) return;
            ValidateDate();
            NotifyDirtyState();
        }
    }
    public string? Description
    {
        get => _description;
        set
        {
            if (!SetProperty(ref _description, value)) return;
            ValidateDescription();
            NotifyDirtyState();
        }
    }
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!SetProperty(ref _isSaving, value)) return;
            (RepayCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (PayFullAmountCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }
    public bool HasUnsavedChanges => _debt != null && Snapshot() != _snapshot;
    public string AmountError => GetFirstError(nameof(Amount));
    public string DateError => GetFirstError(nameof(Date));
    public string DescriptionError => GetFirstError(nameof(Description));
    public ICommand RepayCommand { get; }
    public ICommand PayFullAmountCommand { get; }
    public ICommand CancelCommand { get; }
    public Transaction? SavedTransaction { get; private set; }
    public Func<Task>? OnSaved { get; set; }
    public Action? OnCancelled { get; set; }

    public void Initialize(DebtItem debt)
    {
        Debt = debt;
        _date = DateTime.Now;
        OnPropertyChanged(nameof(Date));
        PaymentType = PaymentType.Cash;
        Description = null;
        IsSaving = false;
        SavedTransaction = null;
        ClearErrors(nameof(Amount));
        ClearErrors(nameof(Date));
        ClearErrors(nameof(Description));
        SetFullAmount();
        _snapshot = Snapshot();
        NotifyDirtyState();
        NotifyCalculatedProperties();
    }

    private void SetFullAmount() => AmountText = _debt.RemainingAmount.ToString(CultureInfo.CurrentCulture);

    private void Cancel()
    {
        if (IsSaving) return;
        if (!HasUnsavedChanges || _dialogService.ShowConfirmation(
                "Закрыть форму и потерять несохранённые изменения?", "Несохранённые изменения"))
            OnCancelled?.Invoke();
    }

    private string Snapshot() => string.Join('|', AmountText, PaymentType, Date.Ticks, Description);

    private void ValidateAmount()
    {
        if (_amount <= 0)
            SetErrors(nameof(Amount), new[] { "Сумма должна быть больше 0" });
        else if (_amount > FinancialLimits.MaxAmount)
            SetErrors(nameof(Amount), new[] { $"Сумма не может превышать {FinancialLimits.MaxAmount}" });
        else if (_amount > _debt.RemainingAmount)
            SetErrors(nameof(Amount), new[] { $"Сумма не может превышать остаток ({_debt.RemainingAmount:N2} ₽)" });
        else
            ClearErrors(nameof(Amount));
        OnPropertyChanged(nameof(AmountError));
        (RepayCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void ValidateDate()
    {
        if (_date > DateTime.Now)
            SetErrors(nameof(Date), new[] { "Дата погашения не может быть в будущем" });
        else
            ClearErrors(nameof(Date));
        OnPropertyChanged(nameof(DateError));
        (RepayCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void ValidateDescription()
    {
        if ((_description ?? string.Empty).Length > 500)
            SetErrors(nameof(Description), new[] { "Описание не должно превышать 500 символов" });
        else
            ClearErrors(nameof(Description));
        OnPropertyChanged(nameof(DescriptionError));
        (RepayCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private bool CanRepay() => _debt != null && !IsSaving && !HasErrors && Amount > 0 && Amount <= _debt.RemainingAmount;

    private async Task RepayAsync()
    {
        if (IsSaving) return;
        ValidateAmount();
        ValidateDate();
        ValidateDescription();
        if (HasErrors) return;

        IsSaving = true;
        try
        {
            SavedTransaction = await _debtService.RepayAsync(
                _debt.TransactionId, _amount, _paymentType, _date, _description);
            _snapshot = Snapshot();
            _dataChangeService.NotifyDataChanged();
            if (OnSaved != null) await OnSaved();
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            _dialogService.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка создания погашения долга {DebtTransactionId}", _debt.TransactionId);
            if (SavedTransaction != null)
                _toastService.ShowError("Погашение сохранено, но список не удалось обновить");
            else
                _dialogService.ShowError("Не удалось создать погашение. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
        finally
        {
            IsSaving = false;
            NotifyDirtyState();
        }
    }

    private void NotifyCalculatedProperties()
    {
        OnPropertyChanged(nameof(RemainingAfterPayment));
        OnPropertyChanged(nameof(RemainingAfterPaymentText));
        OnPropertyChanged(nameof(RepayButtonText));
    }

    private void NotifyDirtyState() => OnPropertyChanged(nameof(HasUnsavedChanges));
}
