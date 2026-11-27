using AutoKassa.Models.Receipts;

namespace AutoKassa.Services.Receipts;

public interface IDebtReceiptExportService
{
    string GetFilePath(DebtReceiptDocument document, string extension);
    Task<string> ExportPdfAsync(DebtReceiptDocument document, bool overwrite, CancellationToken ct = default);
    Task<string> ExportDocxAsync(DebtReceiptDocument document, bool overwrite, CancellationToken ct = default);
}
