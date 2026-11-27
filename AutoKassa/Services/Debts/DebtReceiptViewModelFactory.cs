using AutoKassa.ViewModels;

namespace AutoKassa.Services.Debts;

public sealed class DebtReceiptViewModelFactory : IDebtReceiptViewModelFactory
{
    private readonly IServiceProvider _provider;
    public DebtReceiptViewModelFactory(IServiceProvider provider) => _provider = provider;
    public DebtReceiptViewModel Create() => (DebtReceiptViewModel)_provider.GetService(typeof(DebtReceiptViewModel))!;
}
