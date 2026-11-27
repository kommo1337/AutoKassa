using AutoKassa.Models.Receipts;

namespace AutoKassa.Services.Receipts;

public interface IDebtReceiptService
{
    Task<DebtReceiptDocument> GetOrCreateAsync(int debtTransactionId, CancellationToken ct = default);
    Task<DebtReceiptDocument?> GetCurrentAsync(int debtTransactionId, CancellationToken ct = default);
    Task SaveAsync(DebtReceiptDocument document, CancellationToken ct = default);
    Task RefreshAsync(int debtTransactionId, CancellationToken ct = default);
    Task RefreshPartyDetailsAsync(int? counterpartyId = null, CancellationToken ct = default);
    string Render(DebtReceiptDocument document);
}
