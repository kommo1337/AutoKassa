using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Receipts;
using AutoKassa.Models.Reports;
using AutoKassa.Services;
using AutoKassa.Services.Debts;
using AutoKassa.Services.Receipts;
using AutoKassa.ViewModels;

namespace AutoKassa.Tests.Infrastructure;

public sealed class FakeExportService : IExportService
{
    public DebtReport? LastDebtReport { get; private set; }
    public Exception? DebtExportException { get; set; }

    public Task<string> ExportDebtReportToPdfAsync(DebtReport report) => ExportDebt(report, "debts.pdf");
    public Task<string> ExportDebtReportToExcelAsync(DebtReport report) => ExportDebt(report, "debts.xlsx");

    private Task<string> ExportDebt(DebtReport report, string path)
    {
        if (DebtExportException != null) throw DebtExportException;
        LastDebtReport = report;
        return Task.FromResult(path);
    }

    public Task<string> ExportBalanceReportToPdfAsync(BalanceReport report) => throw new NotSupportedException();
    public Task<string> ExportBalanceReportToExcelAsync(BalanceReport report) => throw new NotSupportedException();
    public Task<string> ExportCategoryReportToPdfAsync(CategoryReport report) => throw new NotSupportedException();
    public Task<string> ExportCategoryReportToExcelAsync(CategoryReport report) => throw new NotSupportedException();
    public Task<string> ExportTransactionDetailReportToPdfAsync(TransactionDetailReport report) => throw new NotSupportedException();
    public Task<string> ExportTransactionDetailReportToExcelAsync(TransactionDetailReport report) => throw new NotSupportedException();
}

public class FakeDebtReceiptService : IDebtReceiptService
{
    public DebtReceiptDocument Document { get; set; } = new()
    {
        DebtTransactionId = 1,
        CounterpartyName = "Тест",
        Template = "Должник: {{DebtorName}}",
        DebtorName = "Иван",
        OriginalAmount = 100,
        RemainingAmount = 100
    };
    public int SaveCount { get; private set; }
    public Exception? RefreshException { get; set; }
    public TaskCompletionSource<DebtReceiptDocument>? InitializationGate { get; set; }

    public async Task<DebtReceiptDocument> GetOrCreateAsync(int debtTransactionId, CancellationToken ct = default)
    {
        if (InitializationGate != null) return await InitializationGate.Task;
        Document.DebtTransactionId = debtTransactionId;
        return Document;
    }

    public Task<DebtReceiptDocument?> GetCurrentAsync(int debtTransactionId, CancellationToken ct = default)
        => Task.FromResult<DebtReceiptDocument?>(Document);

    public Task SaveAsync(DebtReceiptDocument document, CancellationToken ct = default)
    {
        SaveCount++;
        Document.Exists = true;
        return Task.CompletedTask;
    }

    public Task RefreshAsync(int debtTransactionId, CancellationToken ct = default)
        => RefreshException == null ? Task.CompletedTask : Task.FromException(RefreshException);

    public Task RefreshPartyDetailsAsync(int? counterpartyId = null, CancellationToken ct = default)
        => RefreshException == null ? Task.CompletedTask : Task.FromException(RefreshException);

    public string Render(DebtReceiptDocument document)
    {
        if (document.Template.Contains("{{Unknown}}", StringComparison.Ordinal))
            throw new InvalidOperationException("Неизвестный placeholder: {{Unknown}}");
        return document.Template.Replace("{{DebtorName}}", document.DebtorName);
    }
}

public sealed class FakeDebtReceiptPrintService : IDebtReceiptPrintService
{
    public bool Result { get; set; } = true;
    public Task<bool> PrintAsync(DebtReceiptDocument document, CancellationToken ct = default) => Task.FromResult(Result);
}

public sealed class FakeDebtReceiptExportService : IDebtReceiptExportService
{
    public string GetFilePath(DebtReceiptDocument document, string extension) => $"receipt-{document.DebtTransactionId}.{extension}";
    public Task<string> ExportPdfAsync(DebtReceiptDocument document, bool overwrite, CancellationToken ct = default)
        => Task.FromResult(GetFilePath(document, "pdf"));
    public Task<string> ExportDocxAsync(DebtReceiptDocument document, bool overwrite, CancellationToken ct = default)
        => Task.FromResult(GetFilePath(document, "docx"));
}

public sealed class FakeDebtReceiptViewModelFactory : IDebtReceiptViewModelFactory
{
    private readonly FakeDebtReceiptService _receipts;
    private readonly FakeDebtReceiptExportService _exports;
    private readonly FakeDebtReceiptPrintService _print;
    private readonly IDialogService _dialog;
    private readonly IToastNotificationService _toast;

    public FakeDebtReceiptViewModelFactory(FakeDebtReceiptService receipts, FakeDebtReceiptExportService exports,
        FakeDebtReceiptPrintService print, IDialogService dialog, IToastNotificationService toast)
    {
        _receipts = receipts;
        _exports = exports;
        _print = print;
        _dialog = dialog;
        _toast = toast;
    }

    public DebtReceiptViewModel Create() => new(_receipts, _exports, _print, _dialog, _toast);
}

public sealed class FaultableDebtService : IDebtService
{
    private readonly IDebtService _inner;
    public Exception? GetDebtsException { get; set; }
    public int GetDebtsCallCount { get; private set; }
    public int GetPaymentsCallCount { get; private set; }

    public FaultableDebtService(IDebtService inner) => _inner = inner;

    public Task<IReadOnlyList<DebtItem>> GetDebtsAsync(OperationType? direction = null, int? counterpartyId = null,
        DebtStatus? status = null, int pageNumber = 1, int pageSize = int.MaxValue, CancellationToken ct = default)
    {
        GetDebtsCallCount++;
        if (GetDebtsException != null) throw GetDebtsException;
        return _inner.GetDebtsAsync(direction, counterpartyId, status, pageNumber, pageSize, ct);
    }

    public Task<IReadOnlyList<DebtPaymentInfo>> GetPaymentsAsync(int debtTransactionId, CancellationToken ct = default)
    {
        GetPaymentsCallCount++;
        return _inner.GetPaymentsAsync(debtTransactionId, ct);
    }

    public Task<Transaction> RepayAsync(int debtTransactionId, decimal amount, PaymentType paymentType,
        DateTime date, string? description = null, CancellationToken ct = default)
        => _inner.RepayAsync(debtTransactionId, amount, paymentType, date, description, ct);
    public Task WriteOffAsync(int debtTransactionId, CancellationToken ct = default) => _inner.WriteOffAsync(debtTransactionId, ct);
    public Task<decimal> GetRemainingAmountAsync(int debtTransactionId, CancellationToken ct = default)
        => _inner.GetRemainingAmountAsync(debtTransactionId, ct);
    public Task RecalculateStatusAsync(int debtTransactionId, CancellationToken ct = default)
        => _inner.RecalculateStatusAsync(debtTransactionId, ct);
}
