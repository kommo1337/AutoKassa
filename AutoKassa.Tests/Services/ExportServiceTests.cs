using System.Reflection;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;
using AutoKassa.Services;
using ClosedXML.Excel;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.Services;

public sealed class ExportServiceTests
{
    [Fact]
    public async Task DebtExcel_UsesRussianCounterpartyTypesAndDebtStatuses()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AutoKassa.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var service = new ExportService();
        typeof(ExportService).GetField("_exportFolder", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, directory);
        var report = new DebtReport
        {
            DateFrom = new DateTime(2026, 1, 1),
            DateTo = new DateTime(2026, 1, 31),
            Items = new List<DebtItem>
            {
                new() { CounterpartyType = CounterpartyType.Supplier, Status = DebtStatus.Active },
                new() { CounterpartyType = CounterpartyType.Client, Status = DebtStatus.Repaid },
                new() { CounterpartyType = CounterpartyType.Branch, Status = DebtStatus.WrittenOff }
            }
        };

        try
        {
            var path = await service.ExportDebtReportToExcelAsync(report);

            using var workbook = new XLWorkbook(path);
            var sheet = workbook.Worksheets.Single();
            sheet.Cell(10, 3).GetString().Should().Be("Поставщик");
            sheet.Cell(10, 8).GetString().Should().Be("Активен");
            sheet.Cell(11, 3).GetString().Should().Be("Клиент");
            sheet.Cell(11, 8).GetString().Should().Be("Погашён");
            sheet.Cell(12, 3).GetString().Should().Be("Филиал");
            sheet.Cell(12, 8).GetString().Should().Be("Списан");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
