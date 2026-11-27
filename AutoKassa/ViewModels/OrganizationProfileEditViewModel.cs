using System.Windows.Input;
using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Services;
using AutoKassa.Services.Receipts;

namespace AutoKassa.ViewModels;

public sealed class OrganizationProfileEditViewModel : ViewModelBase
{
    private readonly IOrganizationProfileService _profileService;
    private readonly IDialogService _dialogService;
    private readonly IToastNotificationService _toastService;
    private string? _name, _legalName, _inn, _ogrn, _address, _city, _phone, _signatory, _authorityBasis;

    public OrganizationProfileEditViewModel(IOrganizationProfileService profileService, IDialogService dialogService, IToastNotificationService toastService)
    {
        _profileService = profileService; _dialogService = dialogService; _toastService = toastService;
        SaveCommand = new AsyncRelayCommand(SaveAsync); CancelCommand = new RelayCommand(_ => OnClose?.Invoke(false));
        Initialization = LoadAsync();
    }
    public Task Initialization { get; }
    public Action<bool>? OnClose { get; set; }
    public string? Name { get => _name; set => SetProperty(ref _name, value); }
    public string? LegalName { get => _legalName; set => SetProperty(ref _legalName, value); }
    public string? Inn { get => _inn; set => SetProperty(ref _inn, value); }
    public string? Ogrn { get => _ogrn; set => SetProperty(ref _ogrn, value); }
    public string? Address { get => _address; set => SetProperty(ref _address, value); }
    public string? City { get => _city; set => SetProperty(ref _city, value); }
    public string? Phone { get => _phone; set => SetProperty(ref _phone, value); }
    public string? Signatory { get => _signatory; set => SetProperty(ref _signatory, value); }
    public string? AuthorityBasis { get => _authorityBasis; set => SetProperty(ref _authorityBasis, value); }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    private async Task LoadAsync()
    {
        var p = await _profileService.GetAsync();
        Name = p.Name; LegalName = p.LegalName; Inn = p.Inn; Ogrn = p.Ogrn; Address = p.Address; City = p.City; Phone = p.Phone; Signatory = p.Signatory; AuthorityBasis = p.AuthorityBasis;
    }
    private async Task SaveAsync()
    {
        try
        {
            await _profileService.SaveAsync(new OrganizationProfile { Name = Name, LegalName = LegalName, Inn = Inn, Ogrn = Ogrn, Address = Address, City = City, Phone = Phone, Signatory = Signatory, AuthorityBasis = AuthorityBasis });
            _toastService.ShowSuccess("Реквизиты сохранены"); OnClose?.Invoke(true);
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "Ошибка сохранения реквизитов организации"); _dialogService.ShowError("Не удалось сохранить реквизиты"); }
    }
}
