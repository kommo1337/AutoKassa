using System.Runtime.CompilerServices;
using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;

namespace AutoKassa.ViewModels;

public sealed class CounterpartyEditViewModel : ViewModelBase
{
    private readonly ICounterpartyService _counterpartyService;
    private readonly IDialogService _dialogService;
    private readonly IToastNotificationService _toastService;
    private readonly Counterparty? _existing;
    private string _name = string.Empty;
    private CounterpartyType _type = CounterpartyType.Client;
    private string? _phone;
    private string? _notes;
    private bool _isActive = true;
    private bool _isSaving;
    private bool _isOrganization;
    private bool _isDetailsExpanded;
    private string? _fullName;
    private string? _address;
    private string? _inn;
    private string? _ogrn;
    private string? _passportSeriesNumber;
    private string? _passportIssuedBy;
    private string? _passportDivisionCode;
    private string? _representative;
    private string? _authorityBasis;
    private DateTime? _passportIssueDate;
    private string _snapshot = string.Empty;

    public CounterpartyEditViewModel(ICounterpartyService counterpartyService, IDialogService dialogService,
        IToastNotificationService toastService, Counterparty? existing)
    {
        _counterpartyService = counterpartyService;
        _dialogService = dialogService;
        _toastService = toastService;
        _existing = existing;
        SaveCommand = new AsyncRelayCommand(SaveAsync, CanSave);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => !IsSaving);
        ToggleDetailsCommand = new RelayCommand(_ => IsDetailsExpanded = !IsDetailsExpanded);
        if (existing != null)
        {
            _name = existing.Name;
            _type = existing.Type;
            _phone = existing.Phone;
            _notes = existing.Notes;
            _isActive = existing.IsActive;
            _isOrganization = existing.IsOrganization;
            _fullName = existing.FullName;
            _address = existing.Address;
            _inn = existing.Inn;
            _ogrn = existing.Ogrn;
            _passportSeriesNumber = existing.PassportSeriesNumber;
            _passportIssuedBy = existing.PassportIssuedBy;
            _passportIssueDate = existing.PassportIssueDate;
            _passportDivisionCode = existing.PassportDivisionCode;
            _representative = existing.Representative;
            _authorityBasis = existing.AuthorityBasis;
            _isDetailsExpanded = new string?[]
            {
                existing.FullName, existing.Address, existing.Inn, existing.Ogrn,
                existing.PassportSeriesNumber, existing.PassportIssuedBy,
                existing.PassportDivisionCode, existing.Representative, existing.AuthorityBasis
            }.Any(value => !string.IsNullOrWhiteSpace(value)) || existing.PassportIssueDate.HasValue;
        }
        _snapshot = Snapshot();
    }

    public bool IsEditMode => _existing != null;
    public string Title => IsEditMode ? "Редактировать контрагента" : "Новый контрагент";
    public IEnumerable<CounterpartyType> AvailableTypes => Enum.GetValues<CounterpartyType>();
    public string Name
    {
        get => _name;
        set
        {
            if (!SetProperty(ref _name, value)) return;
            ValidateName();
            NotifyDirtyState();
        }
    }
    public CounterpartyType Type { get => _type; set => SetEditProperty(ref _type, value); }
    public string? Phone
    {
        get => _phone;
        set
        {
            if (!SetProperty(ref _phone, value)) return;
            ValidatePhone();
            NotifyDirtyState();
        }
    }
    public string? Notes
    {
        get => _notes;
        set
        {
            if (!SetProperty(ref _notes, value)) return;
            ValidateNotes();
            NotifyDirtyState();
        }
    }
    public bool IsActive { get => _isActive; set => SetEditProperty(ref _isActive, value); }
    public bool IsOrganization
    {
        get => _isOrganization;
        set
        {
            if (!SetProperty(ref _isOrganization, value)) return;
            OnPropertyChanged(nameof(IsIndividual));
            NotifyDirtyState();
        }
    }
    public bool IsIndividual { get => !IsOrganization; set { if (value) IsOrganization = false; } }
    public string? FullName { get => _fullName; set => SetEditProperty(ref _fullName, value); }
    public string? Address { get => _address; set => SetEditProperty(ref _address, value); }
    public string? Inn { get => _inn; set => SetEditProperty(ref _inn, value); }
    public string? Ogrn { get => _ogrn; set => SetEditProperty(ref _ogrn, value); }
    public string? PassportSeriesNumber { get => _passportSeriesNumber; set => SetEditProperty(ref _passportSeriesNumber, value); }
    public string? PassportIssuedBy { get => _passportIssuedBy; set => SetEditProperty(ref _passportIssuedBy, value); }
    public DateTime? PassportIssueDate { get => _passportIssueDate; set => SetEditProperty(ref _passportIssueDate, value); }
    public string? PassportDivisionCode { get => _passportDivisionCode; set => SetEditProperty(ref _passportDivisionCode, value); }
    public string? Representative { get => _representative; set => SetEditProperty(ref _representative, value); }
    public string? AuthorityBasis { get => _authorityBasis; set => SetEditProperty(ref _authorityBasis, value); }
    public bool IsDetailsExpanded
    {
        get => _isDetailsExpanded;
        set
        {
            if (SetProperty(ref _isDetailsExpanded, value)) OnPropertyChanged(nameof(DetailsButtonText));
        }
    }
    public string DetailsButtonText => IsDetailsExpanded ? "Реквизиты для документов ▲" : "Реквизиты для документов ▼";
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!SetProperty(ref _isSaving, value)) return;
            (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }
    public bool HasUnsavedChanges => Snapshot() != _snapshot;
    public string NameError => GetFirstError(nameof(Name));
    public string PhoneError => GetFirstError(nameof(Phone));
    public string NotesError => GetFirstError(nameof(Notes));
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ToggleDetailsCommand { get; }
    public Func<Task>? OnSaved { get; set; }
    public Action? OnCancelled { get; set; }
    public Counterparty? SavedCounterparty { get; private set; }

    private bool CanSave() => !IsSaving && !HasErrors && !string.IsNullOrWhiteSpace(Name);

    private async Task SaveAsync()
    {
        if (IsSaving) return;
        ValidateName();
        ValidatePhone();
        ValidateNotes();
        if (HasErrors) return;
        IsSaving = true;
        try
        {
            var counterparty = new Counterparty
            {
                Id = _existing?.Id ?? 0,
                Version = _existing?.Version ?? 0,
                Name = Name.Trim(),
                Type = Type,
                Phone = Clean(Phone),
                Notes = Clean(Notes),
                IsActive = IsEditMode ? IsActive : true,
                IsOrganization = IsOrganization,
                FullName = Clean(FullName),
                Address = Clean(Address),
                Inn = Clean(Inn),
                Ogrn = Clean(Ogrn),
                PassportSeriesNumber = Clean(PassportSeriesNumber),
                PassportIssuedBy = Clean(PassportIssuedBy),
                PassportIssueDate = PassportIssueDate,
                PassportDivisionCode = Clean(PassportDivisionCode),
                Representative = Clean(Representative),
                AuthorityBasis = Clean(AuthorityBasis)
            };
            if (IsEditMode) await _counterpartyService.UpdateAsync(counterparty);
            else counterparty = await _counterpartyService.AddAsync(counterparty);
            SavedCounterparty = counterparty;
            _snapshot = Snapshot();
            _toastService.ShowSuccess(IsEditMode ? "Контрагент сохранён" : "Контрагент добавлен");
            if (OnSaved != null) await OnSaved();
        }
        catch (InvalidOperationException ex)
        {
            // Бизнес-правило из сервиса — текст уже понятен пользователю
            _dialogService.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка сохранения контрагента");
            if (SavedCounterparty != null)
                _toastService.ShowError("Контрагент сохранён, но список не удалось обновить");
            else
                _dialogService.ShowError("Не удалось сохранить контрагента. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
        }
        finally
        {
            IsSaving = false;
            NotifyDirtyState();
        }
    }

    private void Cancel()
    {
        if (IsSaving) return;
        if (!HasUnsavedChanges || _dialogService.ShowConfirmation(
                "Закрыть форму и потерять несохранённые изменения?", "Несохранённые изменения"))
            OnCancelled?.Invoke();
    }

    private string Snapshot() => string.Join('|', Name, Type, Phone, Notes, IsActive, IsOrganization,
        FullName, Address, Inn, Ogrn, PassportSeriesNumber, PassportIssuedBy, PassportIssueDate?.Ticks,
        PassportDivisionCode, Representative, AuthorityBasis);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void ValidateName()
    {
        if (string.IsNullOrWhiteSpace(Name)) SetErrors(nameof(Name), new[] { "Название контрагента обязательно" });
        else if (Name.Length > 150) SetErrors(nameof(Name), new[] { "Название не должно превышать 150 символов" });
        else ClearErrors(nameof(Name));
        OnPropertyChanged(nameof(NameError));
        (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void ValidatePhone()
    {
        if ((Phone ?? string.Empty).Length > 20) SetErrors(nameof(Phone), new[] { "Телефон не должен превышать 20 символов" });
        else ClearErrors(nameof(Phone));
        OnPropertyChanged(nameof(PhoneError));
        (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void ValidateNotes()
    {
        if ((Notes ?? string.Empty).Length > 500) SetErrors(nameof(Notes), new[] { "Примечания не должны превышать 500 символов" });
        else ClearErrors(nameof(Notes));
        OnPropertyChanged(nameof(NotesError));
        (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void SetEditProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (!SetProperty(ref field, value, propertyName)) return;
        NotifyDirtyState();
    }

    private void NotifyDirtyState() => OnPropertyChanged(nameof(HasUnsavedChanges));
}
