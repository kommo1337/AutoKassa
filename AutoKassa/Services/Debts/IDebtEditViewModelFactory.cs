using AutoKassa.Models;
using AutoKassa.ViewModels;

namespace AutoKassa.Services.Debts;

public interface IDebtEditViewModelFactory
{
    DebtEditViewModel CreateForAdd(int? counterpartyId = null);
    DebtEditViewModel CreateForEdit(Transaction transaction);
}
