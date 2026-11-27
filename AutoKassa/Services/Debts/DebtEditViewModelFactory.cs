using AutoKassa.Models;
using AutoKassa.ViewModels;

namespace AutoKassa.Services.Debts;

public sealed class DebtEditViewModelFactory : IDebtEditViewModelFactory
{
    private readonly ITransactionService _transactionService;
    private readonly ICategoryService _categoryService;
    private readonly ICounterpartyService _counterpartyService;
    private readonly IDialogService _dialogService;
    private readonly IToastNotificationService _toastService;

    public DebtEditViewModelFactory(ITransactionService transactionService, ICategoryService categoryService,
        ICounterpartyService counterpartyService, IDialogService dialogService, IToastNotificationService toastService)
    {
        _transactionService = transactionService;
        _categoryService = categoryService;
        _counterpartyService = counterpartyService;
        _dialogService = dialogService;
        _toastService = toastService;
    }

    public DebtEditViewModel CreateForAdd(int? counterpartyId = null)
        => new(_transactionService, _categoryService, _counterpartyService, _dialogService, _toastService, null, counterpartyId);

    public DebtEditViewModel CreateForEdit(Transaction transaction)
        => new(_transactionService, _categoryService, _counterpartyService, _dialogService, _toastService, transaction, null);
}
