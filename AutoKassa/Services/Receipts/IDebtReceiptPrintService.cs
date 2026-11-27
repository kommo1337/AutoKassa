using AutoKassa.Models.Receipts;

namespace AutoKassa.Services.Receipts;

public interface IDebtReceiptPrintService
{
    Task<bool> PrintAsync(DebtReceiptDocument document, CancellationToken ct = default);
}
