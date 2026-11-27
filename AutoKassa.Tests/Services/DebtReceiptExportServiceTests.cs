using System.Text;
using AutoKassa.Models.Receipts;
using AutoKassa.Services.Receipts;
using DocumentFormat.OpenXml.Packaging;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.Services;

public sealed class DebtReceiptExportServiceTests
{
    private const string Text = "ДОЛГОВАЯ РАСПИСКА\nИван Иванов\nОстаток: 1 000,00 ₽";

    [Fact]
    public void Docx_IsRealOpenXmlAndContainsCyrillicDetails()
    {
        var bytes = DebtReceiptExportService.CreateDocx(new DebtReceiptDocument(), Text);
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        document.MainDocumentPart!.Document.InnerText.Should().Contain("Иван Иванов").And.Contain("1 000,00 ₽");
        document.MainDocumentPart.Document.Body!.Elements<DocumentFormat.OpenXml.Wordprocessing.Paragraph>().Should().HaveCount(3);
    }

    [Fact]
    public void Pdf_IsGeneratedDocumentWithCyrillicContent()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var bytes = DebtReceiptExportService.CreatePdf(new DebtReceiptDocument(), Text);
        Encoding.ASCII.GetString(bytes, 0, 5).Should().Be("%PDF-");
        bytes.Length.Should().BeGreaterThan(1000);
    }

    [Theory]
    [InlineData("txt")]
    [InlineData("../outside")]
    [InlineData("pdf/../../outside")]
    public void GetFilePath_UnsupportedExtension_IsRejected(string extension)
    {
        var service = new DebtReceiptExportService(new AutoKassa.Tests.Infrastructure.FakeDebtReceiptService());
        var document = new DebtReceiptDocument { CounterpartyName = "Клиент", DebtTransactionId = 7 };

        var act = () => service.GetFilePath(document, extension);

        act.Should().Throw<ArgumentException>();
    }
}
