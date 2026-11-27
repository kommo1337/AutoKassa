using System.Collections.ObjectModel;
using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;

namespace AutoKassa.ViewModels;

public sealed class DebtListItemViewModel : ViewModelBase
{
    private DebtItem _debt;
    private bool _isExpanded;
    private bool _isPaymentsLoading;
    private bool _paymentsLoaded;
    private string? _paymentsLoadError;
    private string _groupTitle = string.Empty;

    public DebtListItemViewModel(DebtItem debt)
    {
        _debt = debt;
        ToggleDetailsCommand = new RelayCommand(_ => IsExpanded = !IsExpanded);
        RetryPaymentsCommand = new AsyncRelayCommand(() => LoadPaymentsCoreAsync(true), () => !IsPaymentsLoading);
    }

    public DebtItem Debt => _debt;
    public int Id => Debt.TransactionId;
    public bool IsActive => Debt.Status == DebtStatus.Active;
    public bool IsRepaid => Debt.Status == DebtStatus.Repaid;
    public bool IsWrittenOff => Debt.Status == DebtStatus.WrittenOff;
    public bool IsPartiallyRepaid => Debt.RepaidAmount > 0 && Debt.RemainingAmount > 0 && IsActive;
    public bool HasPayments => Debt.RepaidAmount > 0 || Payments.Count > 0;
    public bool CanRepay => IsActive && Debt.RemainingAmount > 0;
    public bool CanWriteOff => IsActive && !HasPayments;
    public string WriteOffToolTip => IsActive && HasPayments
        ? "Сначала удалите погашения"
        : "Списать долг без движения денег";
    public string DirectionText => Debt.Direction == OperationType.Income ? "Нам должны" : "Мы должны";
    public string StatusText => Debt.Status switch
    {
        DebtStatus.Active => "Активен",
        DebtStatus.Repaid => "Погашён",
        DebtStatus.WrittenOff => "Списан",
        _ => "—"
    };
    public string DescriptionText => string.IsNullOrWhiteSpace(Debt.Description) ? "Без описания" : Debt.Description!;
    public string AmountLabel => Debt.Status switch
    {
        DebtStatus.Repaid => "Погашено",
        DebtStatus.WrittenOff => "Списано",
        _ => "Остаток"
    };
    public decimal DisplayAmount => IsActive ? Debt.RemainingAmount : Debt.Amount;
    public double Progress => IsRepaid
        ? 100
        : Debt.Amount <= 0
            ? 0
            : Math.Max(0, Math.Min(100, (double)(Debt.RepaidAmount / Debt.Amount * 100m)));
    public int ProgressPercent => (int)Math.Round(Progress);
    public bool ShowProgress => IsRepaid || Debt.RepaidAmount > 0;
    public string ProgressText => $"Погашено {(IsRepaid ? Debt.Amount : Debt.RepaidAmount):N2} из {Debt.Amount:N2} ₽ · {ProgressPercent} %";
    public bool IsDueDateOverdue => Debt.IsOverdue;
    public string DueDateText
    {
        get
        {
            if (!Debt.DebtDueDate.HasValue) return "Без срока";
            var dueDate = Debt.DebtDueDate.Value.Date;
            if (!IsActive) return $"Срок: {dueDate:dd.MM.yyyy}";
            var days = (dueDate - DateTime.Today).Days;
            if (days < 0) return $"Просрочен на {-days} дн. · {dueDate:dd.MM.yyyy}";
            if (days == 0) return "Сегодня";
            return $"Через {days} дн. · {dueDate:dd.MM.yyyy}";
        }
    }

    public string GroupTitle
    {
        get => _groupTitle;
        set => SetProperty(ref _groupTitle, value);
    }

    public ObservableCollection<DebtPaymentInfo> Payments { get; } = new();
    public Func<int, Task<IReadOnlyList<DebtPaymentInfo>>>? LoadPayments { get; set; }
    public bool IsPaymentsLoading
    {
        get => _isPaymentsLoading;
        private set
        {
            if (!SetProperty(ref _isPaymentsLoading, value)) return;
            NotifyPaymentStates();
            (RetryPaymentsCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }
    public bool PaymentsLoaded
    {
        get => _paymentsLoaded;
        private set
        {
            if (!SetProperty(ref _paymentsLoaded, value)) return;
            NotifyPaymentStates();
        }
    }
    public string? PaymentsLoadError
    {
        get => _paymentsLoadError;
        private set
        {
            if (!SetProperty(ref _paymentsLoadError, value)) return;
            OnPropertyChanged(nameof(HasPaymentsLoadError));
            NotifyPaymentStates();
        }
    }
    public bool HasPaymentsLoadError => !string.IsNullOrEmpty(PaymentsLoadError);
    public bool HasPaymentRecords => Payments.Count > 0;
    public bool ShowEmptyPayments => IsExpanded && PaymentsLoaded && !IsPaymentsLoading && !HasPaymentsLoadError && Payments.Count == 0;
    public bool ShowPaymentsList => IsExpanded && PaymentsLoaded && !HasPaymentsLoadError && Payments.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value)) return;
            NotifyPaymentStates();
            if (value) StartPaymentsLoad();
        }
    }

    public ICommand ToggleDetailsCommand { get; }
    public ICommand RetryPaymentsCommand { get; }
    public ICommand? EditCommand { get; set; }
    public ICommand? RepayCommand { get; set; }
    public ICommand? WriteOffCommand { get; set; }
    public ICommand? DeleteCommand { get; set; }
    public ICommand? ReceiptCommand { get; set; }
    public ICommand? PrintCommand { get; set; }
    public ICommand? ExportPdfCommand { get; set; }
    public ICommand? ExportWordCommand { get; set; }
    public ICommand? DeletePaymentCommand { get; set; }

    public void UpdateDebt(DebtItem debt)
    {
        _debt = debt;
        OnPropertyChanged(nameof(Debt));
        NotifyDebtDerivedProperties();
    }

    public Task RefreshPaymentsAsync() => LoadPaymentsCoreAsync(true);

    private async void StartPaymentsLoad() => await LoadPaymentsCoreAsync(false);

    private async Task LoadPaymentsCoreAsync(bool force)
    {
        if (IsPaymentsLoading || (!force && PaymentsLoaded)) return;
        if (LoadPayments == null)
        {
            PaymentsLoaded = true;
            return;
        }

        IsPaymentsLoading = true;
        PaymentsLoadError = null;
        try
        {
            var payments = await LoadPayments(Id);
            Payments.Clear();
            foreach (var payment in payments) Payments.Add(payment);
            PaymentsLoaded = true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка загрузки погашений долга {DebtId}", Id);
            PaymentsLoaded = false;
            PaymentsLoadError = "Не удалось загрузить погашения. Попробуйте ещё раз.";
        }
        finally
        {
            IsPaymentsLoading = false;
            NotifyPaymentsChanged();
        }
    }

    private void NotifyPaymentsChanged()
    {
        OnPropertyChanged(nameof(HasPayments));
        OnPropertyChanged(nameof(CanWriteOff));
        OnPropertyChanged(nameof(WriteOffToolTip));
        OnPropertyChanged(nameof(HasPaymentRecords));
        NotifyPaymentStates();
    }

    private void NotifyPaymentStates()
    {
        OnPropertyChanged(nameof(ShowEmptyPayments));
        OnPropertyChanged(nameof(ShowPaymentsList));
    }

    private void NotifyDebtDerivedProperties()
    {
        foreach (var name in new[]
        {
            nameof(IsActive), nameof(IsRepaid), nameof(IsWrittenOff), nameof(IsPartiallyRepaid),
            nameof(HasPayments), nameof(CanRepay), nameof(CanWriteOff), nameof(WriteOffToolTip),
            nameof(DirectionText), nameof(StatusText), nameof(DescriptionText), nameof(AmountLabel),
            nameof(DisplayAmount), nameof(Progress), nameof(ProgressPercent), nameof(ShowProgress),
            nameof(ProgressText), nameof(IsDueDateOverdue), nameof(DueDateText), nameof(HasPaymentRecords)
        })
            OnPropertyChanged(name);
        NotifyPaymentStates();
    }
}
