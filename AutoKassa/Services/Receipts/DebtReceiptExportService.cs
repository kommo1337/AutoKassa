using System.IO;
using AutoKassa.Helpers;
using AutoKassa.Models.Receipts;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Document = QuestPDF.Fluent.Document;
using PageSize = DocumentFormat.OpenXml.Wordprocessing.PageSize;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Serilog;

namespace AutoKassa.Services.Receipts;

public sealed class DebtReceiptExportService : IDebtReceiptExportService
{
    private readonly IDebtReceiptService _receiptService;
    private readonly string _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AutoKassa", "Receipts");

    public DebtReceiptExportService(IDebtReceiptService receiptService)
    {
        _receiptService = receiptService;
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public string GetFilePath(DebtReceiptDocument document, string extension)
    {
        var normalizedExtension = extension?.Trim().TrimStart('.').ToLowerInvariant();
        if (normalizedExtension is not ("pdf" or "docx"))
            throw new ArgumentException("Допустимы только форматы PDF и DOCX", nameof(extension));

        var name = string.Concat(document.CounterpartyName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))
            .Trim().TrimEnd('.');
        if (name.Length > 80) name = name[..80].TrimEnd();
        if (string.IsNullOrWhiteSpace(name)) name = "Контрагент";
        return Path.Combine(_folder, $"Расписка_{name}_Долг-{document.DebtTransactionId}.{normalizedExtension}");
    }

    public Task<string> ExportPdfAsync(DebtReceiptDocument document, bool overwrite, CancellationToken ct = default)
        => Task.Run(() => Export(document, ".pdf", overwrite, CreatePdf), ct);

    public Task<string> ExportDocxAsync(DebtReceiptDocument document, bool overwrite, CancellationToken ct = default)
        => Task.Run(() => Export(document, ".docx", overwrite, CreateDocx), ct);

    private string Export(DebtReceiptDocument document, string extension, bool overwrite, Func<DebtReceiptDocument, string, byte[]> create)
    {
        var path = GetFilePath(document, extension);
        if (File.Exists(path) && !overwrite)
            throw new IOException("Файл расписки уже существует");
        Directory.CreateDirectory(_folder);
        try
        {
            AtomicFile.WriteAllBytes(path, create(document, _receiptService.Render(document)));
            return path;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Ошибка экспорта расписки, долг ID={DebtId}, формат={Extension}", document.DebtTransactionId, extension);
            throw;
        }
    }

    internal static byte[] CreatePdf(DebtReceiptDocument document, string text)
    {
        using var stream = new MemoryStream();
        Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(20, Unit.Millimetre);
            page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(11).LineHeight(1.25f));
            page.Content().Column(column =>
            {
                var lines = text.Replace("\r\n", "\n").Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (i == 0)
                        column.Item().PaddingBottom(12).AlignCenter().Text(line).Bold().FontSize(15);
                    else
                        column.Item().MinHeight(12).Text(line).Justify();
                }
            });
        })).GeneratePdf(stream);
        return stream.ToArray();
    }

    internal static byte[] CreateDocx(DebtReceiptDocument document, string text)
    {
        using var stream = new MemoryStream();
        using (var word = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = word.AddMainDocumentPart();
            main.Document = new DocumentFormat.OpenXml.Wordprocessing.Document(new Body());
            var body = main.Document.Body!;
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var properties = new ParagraphProperties(new SpacingBetweenLines { After = "100", Line = "276", LineRule = LineSpacingRuleValues.Auto });
                if (i == 0) properties.Append(new Justification { Val = JustificationValues.Center });
                else properties.Append(new Justification { Val = JustificationValues.Both });
                var runProperties = new RunProperties(new RunFonts { Ascii = "Arial", HighAnsi = "Arial", ComplexScript = "Arial" }, new FontSize { Val = i == 0 ? "30" : "22" });
                if (i == 0) runProperties.Append(new Bold());
                var paragraph = new Paragraph(properties, new Run(runProperties, new Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve }));
                body.Append(paragraph);
            }
            body.Append(new SectionProperties(
                new PageSize { Width = 11906, Height = 16838 },
                new PageMargin { Top = 1134, Right = 1134, Bottom = 1134, Left = 1418, Header = 708, Footer = 708 }));
            main.Document.Save();
        }
        return stream.ToArray();
    }
}
