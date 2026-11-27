using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Models.Enums;

namespace AutoKassa.ViewModels;

public sealed class CounterpartyDebtItemViewModel : ViewModelBase
{
    public CounterpartyDebtItemViewModel(Counterparty counterparty) => Counterparty = counterparty;
    public Counterparty Counterparty { get; }
    public int Id => Counterparty.Id;
    public string Name => Counterparty.Name;
    public string? Phone => Counterparty.Phone;
    public bool IsActive => Counterparty.IsActive;
    public decimal Receivable { get; set; }
    public decimal Payable { get; set; }
    public int ActiveDebtCount { get; set; }
    public string TypeText => Counterparty.Type switch
    {
        CounterpartyType.Client => "Клиент",
        CounterpartyType.Branch => "Филиал",
        CounterpartyType.Supplier => "Поставщик",
        CounterpartyType.Other => "Прочее",
        _ => "Неизвестно"
    };
    public string TypeAndActivityText => IsActive ? TypeText : $"{TypeText} · Неактивен";
    public bool HasActiveDebts => ActiveDebtCount > 0;
    public bool HasReceivable => Receivable != 0;
    public bool HasPayable => Payable != 0;
}

public sealed class CounterpartyTypeFilterOption
{
    public CounterpartyType? Value { get; init; }
    public string Name { get; init; } = string.Empty;
}
