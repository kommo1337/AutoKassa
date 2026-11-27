using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models.Receipts;
using AutoKassa.Services;
using AutoKassa.Services.Receipts;

namespace AutoKassa.ViewModels;

public sealed class DebtReceiptViewModel : ViewModelBase
{
    private readonly IDebtReceiptService _receiptService;
    private readonly IDebtReceiptExportService _exportService;
    private readonly IDebtReceiptPrintService _printService;
    private readonly IDialogService _dialogService;
    private readonly IToastNotificationService _toastService;
    private DebtReceiptDocument _document = null!;
    private string _template = string.Empty;
    private string _preview = string.Empty;
    private string? _previewError;
    private string? _reason;
    private string? _city;
    private string? _debtorName;
    private string? _creditorName;
    private string? _debtorDetails;
    private string? _creditorDetails;
    private string? _debtorSignatory;
    private string? _creditorSignatory;
    private bool _isBusy;
    private bool _isInitialized;
    private int _debtId;
    private string _busyText = string.Empty;
    private string? _initializationError;
    private string _snapshot = string.Empty;

    public DebtReceiptViewModel(IDebtReceiptService receiptService, IDebtReceiptExportService exportService,
        IDebtReceiptPrintService printService, IDialogService dialogService, IToastNotificationService toastService)
    {
        _receiptService = receiptService;
        _exportService = exportService;
        _printService = printService;
        _dialogService = dialogService;
        _toastService = toastService;
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => IsEditable && !IsBusy && !HasPreviewError && HasUnsavedChanges);
        ExportPdfCommand = new AsyncRelayCommand(() => ExportAsync(false), CanExportOrPrint);
        ExportWordCommand = new AsyncRelayCommand(() => ExportAsync(true), CanExportOrPrint);
        PrintCommand = new AsyncRelayCommand(PrintAsync, CanExportOrPrint);
        ResetTemplateCommand = new RelayCommand(_ => ResetTemplate(), _ => IsEditable && !IsBusy);
        InsertPlaceholderCommand = new RelayCommand<string>(InsertPlaceholder, _ => IsEditable && !IsBusy);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => !IsBusy);
        RetryInitializationCommand = new AsyncRelayCommand(() => InitializeAsync(_debtId), () => !IsBusy);
    }

    public static IReadOnlyList<string> Placeholders { get; } = new[]
    {
        "{{DebtorName}}", "{{CreditorName}}", "{{DebtorDetails}}", "{{CreditorDetails}}",
        "{{DebtorSignatory}}", "{{CreditorSignatory}}",
        "{{OriginalAmount}}", "{{OriginalAmountWords}}", "{{PaidAmount}}", "{{RemainingAmount}}",
        "{{RemainingAmountWords}}", "{{DebtDate}}", "{{DueDate}}", "{{AsOfDate}}", "{{Reason}}", "{{City}}"
    };
    public DebtReceiptDocument Document => _document;
    public string Title => $"Долговая расписка — {_document?.CounterpartyName}";
    public string Subtitle => _document == null ? string.Empty : $"Остаток: {_document.RemainingAmount:N2} ₽";
    public bool IsReadOnly => _document?.IsClosed == true;
    public bool IsEditable => IsInitialized && !IsReadOnly;
    public string ClosedNotice => IsReadOnly
        ? "Долг закрыт. Расписка доступна только для просмотра, экспорта и печати."
        : "Проверьте реквизиты и условия перед подписанием.";
    public bool HasUnsavedChanges => _document != null && StateSnapshot() != _snapshot;
    public string SaveStatusText => !IsInitialized ? string.Empty : HasUnsavedChanges ? "Есть несохранённые изменения" : "Сохранено";
    public string Template
    {
        get => _template;
        set
        {
            if (SetProperty(ref _template, value)) OnEditorChanged();
        }
    }
    public string Preview { get => _preview; private set => SetProperty(ref _preview, value); }
    public string? PreviewError
    {
        get => _previewError;
        private set
        {
            if (!SetProperty(ref _previewError, value)) return;
            OnPropertyChanged(nameof(HasPreviewError));
            RaiseCommandsCanExecuteChanged();
        }
    }
    public bool HasPreviewError => !string.IsNullOrEmpty(PreviewError);
    public string? Reason { get => _reason; set { if (SetProperty(ref _reason, value)) OnEditorChanged(); } }
    public string? City { get => _city; set { if (SetProperty(ref _city, value)) OnEditorChanged(); } }
    public string? DebtorName { get => _debtorName; set { if (SetProperty(ref _debtorName, value)) OnEditorChanged(); } }
    public string? CreditorName { get => _creditorName; set { if (SetProperty(ref _creditorName, value)) OnEditorChanged(); } }
    public string? DebtorDetails { get => _debtorDetails; set { if (SetProperty(ref _debtorDetails, value)) OnEditorChanged(); } }
    public string? CreditorDetails { get => _creditorDetails; set { if (SetProperty(ref _creditorDetails, value)) OnEditorChanged(); } }
    public string? DebtorSignatory { get => _debtorSignatory; set { if (SetProperty(ref _debtorSignatory, value)) OnEditorChanged(); } }
    public string? CreditorSignatory { get => _creditorSignatory; set { if (SetProperty(ref _creditorSignatory, value)) OnEditorChanged(); } }
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            RaiseCommandsCanExecuteChanged();
        }
    }
    public string BusyText { get => _busyText; private set => SetProperty(ref _busyText, value); }
    public bool IsInitialized
    {
        get => _isInitialized;
        private set
        {
            if (!SetProperty(ref _isInitialized, value)) return;
            OnPropertyChanged(nameof(IsEditable));
            OnPropertyChanged(nameof(SaveStatusText));
            RaiseCommandsCanExecuteChanged();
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
    public ICommand SaveCommand { get; }
    public ICommand ExportPdfCommand { get; }
    public ICommand ExportWordCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand ResetTemplateCommand { get; }
    public ICommand InsertPlaceholderCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RetryInitializationCommand { get; }
    public Action? OnClose { get; set; }
    public event Action<string>? PlaceholderInsertionRequested;

    public async Task InitializeAsync(int debtId)
    {
        _debtId = debtId;
        SetBusy(true, "Загрузка расписки…");
        IsInitialized = false;
        InitializationError = null;
        try
        {
            _document = await _receiptService.GetOrCreateAsync(debtId);
            Template = _document.Template;
            Reason = _document.Reason;
            City = _document.City;
            DebtorName = _document.DebtorName;
            CreditorName = _document.CreditorName;
            DebtorDetails = _document.DebtorDetails;
            CreditorDetails = _document.CreditorDetails;
            DebtorSignatory = _document.DebtorSignatory;
            CreditorSignatory = _document.CreditorSignatory;
            UpdateDocument();
            RefreshPreview();
            _snapshot = StateSnapshot();
            IsInitialized = true;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(IsEditable));
            OnPropertyChanged(nameof(ClosedNotice));
            NotifyUnsavedChangesChanged();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка инициализации расписки долга {DebtId}", debtId);
            InitializationError = "Не удалось загрузить расписку. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private string StateSnapshot() => string.Join('|', Template, Reason, City, DebtorName, CreditorName,
        DebtorDetails, CreditorDetails, DebtorSignatory, CreditorSignatory);

    private void UpdateDocument()
    {
        if (_document == null) return;
        _document.Template = Template;
        _document.Reason = Reason ?? string.Empty;
        _document.City = City ?? string.Empty;
        _document.DebtorName = DebtorName ?? string.Empty;
        _document.CreditorName = CreditorName ?? string.Empty;
        _document.DebtorDetails = DebtorDetails ?? string.Empty;
        _document.CreditorDetails = CreditorDetails ?? string.Empty;
        _document.DebtorSignatory = DebtorSignatory ?? string.Empty;
        _document.CreditorSignatory = CreditorSignatory ?? string.Empty;
    }

    private void OnEditorChanged()
    {
        RefreshPreview();
        NotifyUnsavedChangesChanged();
    }

    private void RefreshPreview()
    {
        if (_document == null) return;
        UpdateDocument();
        try
        {
            Preview = _receiptService.Render(_document);
            PreviewError = null;
        }
        catch (InvalidOperationException ex)
        {
            PreviewError = ex.Message;
            Preview = string.Empty;
        }
    }

    private async Task<bool> SaveAsync()
    {
        if (!IsEditable || HasPreviewError || IsBusy) return false;
        SetBusy(true, "Сохранение…");
        try
        {
            UpdateDocument();
            await _receiptService.SaveAsync(_document);
            _snapshot = StateSnapshot();
            _toastService.ShowSuccess("Расписка сохранена");
            return true;
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            _dialogService.ShowError(ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка сохранения расписки долга {DebtId}", _document.DebtTransactionId);
            _dialogService.ShowError("Не удалось сохранить расписку. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            return false;
        }
        finally
        {
            NotifyUnsavedChangesChanged();
            SetBusy(false);
        }
    }

    private async Task ExportAsync(bool word)
    {
        if (!CanExportOrPrint()) return;
        if (!IsReadOnly && HasUnsavedChanges && !await SaveAsync()) return;
        SetBusy(true, word ? "Экспорт Word…" : "Экспорт PDF…");
        try
        {
            var path = _exportService.GetFilePath(_document, word ? "docx" : "pdf");
            if (File.Exists(path) && !_dialogService.ShowConfirmation("Файл уже существует. Заменить его?", "Замена файла")) return;
            path = word ? await _exportService.ExportDocxAsync(_document, true) : await _exportService.ExportPdfAsync(_document, true);
            _toastService.ShowWithAction("Расписка сохранена", "Открыть", () =>
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка экспорта расписки долга {DebtId}", _document.DebtTransactionId);
            _dialogService.ShowError("Не удалось сохранить файл. Закройте его, если он открыт, и попробуйте ещё раз.");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task PrintAsync()
    {
        if (!CanExportOrPrint()) return;
        if (!IsReadOnly && HasUnsavedChanges && !await SaveAsync()) return;
        SetBusy(true, "Подготовка к печати…");
        try
        {
            if (await _printService.PrintAsync(_document)) _toastService.ShowSuccess("Расписка отправлена на печать");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка печати расписки долга {DebtId}", _document.DebtTransactionId);
            _dialogService.ShowError("Не удалось распечатать расписку. Проверьте принтер и попробуйте ещё раз.");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool CanExportOrPrint() => IsInitialized && !IsBusy && !HasPreviewError;

    private void InsertPlaceholder(string? placeholder)
    {
        if (!IsEditable || IsBusy || string.IsNullOrEmpty(placeholder)) return;
        PlaceholderInsertionRequested?.Invoke(placeholder);
    }

    private void ResetTemplate()
    {
        if (!IsEditable || IsBusy) return;
        if (_dialogService.ShowConfirmation(
                "Вернуть стандартный текст? Пользовательские правки будут заменены.", "Стандартный текст"))
            Template = DebtReceiptService.DefaultTemplate;
    }

    private void Cancel()
    {
        if (IsBusy) return;
        if (!HasUnsavedChanges || _dialogService.ShowConfirmation(
                "Закрыть редактор и потерять несохранённые изменения?", "Несохранённые изменения"))
            OnClose?.Invoke();
    }

    private void NotifyUnsavedChangesChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(SaveStatusText));
        RaiseCommandsCanExecuteChanged();
    }

    private void SetBusy(bool busy, string? text = null)
    {
        BusyText = text ?? string.Empty;
        IsBusy = busy;
    }

    private void RaiseCommandsCanExecuteChanged()
    {
        (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ExportPdfCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ExportWordCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (PrintCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ResetTemplateCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (InsertPlaceholderCommand as RelayCommand<string>)?.RaiseCanExecuteChanged();
        (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}
