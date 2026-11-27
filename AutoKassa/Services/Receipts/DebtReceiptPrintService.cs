using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AutoKassa.Models.Receipts;

namespace AutoKassa.Services.Receipts;

public sealed class DebtReceiptPrintService : IDebtReceiptPrintService
{
    private readonly IDebtReceiptService _receiptService;

    public DebtReceiptPrintService(IDebtReceiptService receiptService)
        => _receiptService = receiptService;

    public Task<bool> PrintAsync(DebtReceiptDocument document, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return Task.FromResult(false);
        var width = dialog.PrintableAreaWidth > 0 ? dialog.PrintableAreaWidth : 793.7;
        var height = dialog.PrintableAreaHeight > 0 ? dialog.PrintableAreaHeight : 1122.5;
        var page = new FixedPage { Width = width, Height = height };
        var block = new TextBlock
        {
            Text = _receiptService.Render(document),
            FontFamily = new FontFamily("Arial"),
            FontSize = 14.7,
            Foreground = Brushes.Black,
            TextWrapping = TextWrapping.Wrap,
            Width = width - 150,
            TextAlignment = TextAlignment.Justify
        };
        FixedPage.SetLeft(block, 75);
        FixedPage.SetTop(block, 75);
        page.Children.Add(block);
        var content = new PageContent();
        ((System.Windows.Markup.IAddChild)content).AddChild(page);
        var fixedDocument = new FixedDocument();
        fixedDocument.Pages.Add(content);
        dialog.PrintDocument(fixedDocument.DocumentPaginator, $"Долговая расписка, долг {document.DebtTransactionId}");
        return Task.FromResult(true);
    }
}
