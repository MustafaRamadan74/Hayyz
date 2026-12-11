using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using ACUD.Api.Assistant.Exporting;
using ACUD.Api.Assistant.Tools.Common;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class StreamingExportTests
{
    [Theory]
    [InlineData("=CMD('calc')", "'=CMD('calc')")]
    [InlineData("+1+2", "'+1+2")]
    [InlineData("-100", "'-100")]
    [InlineData("@SUM(A1:A5)", "'@SUM(A1:A5)")]
    [InlineData("\t=IMPORTXML()", "'\t=IMPORTXML()")]
    [InlineData("\r\n=1+1", "'\r\n=1+1")]
    [InlineData("\uFEFF=BAD()", "'\uFEFF=BAD()")]
    [InlineData("شركة طلعت مصطفى — TMG", "شركة طلعت مصطفى — TMG")]
    public void SanitizesFormulaInjectionPrefixesWhilePreservingArabicText(string input, string expected)
    {
        Assert.Equal(expected, StreamingExcelExporter.SanitizeCellText(input));
    }

    [Fact]
    public async Task StreamsTenThousandRowsInSaxModeWithLowMemoryRtlAndGrandTotals()
    {
        var exporter = new StreamingExcelExporter();
        const int rowCount = 10_000;

        static async IAsyncEnumerable<Dictionary<string, object?>> GenerateRows(
            int count,
            [EnumeratorCancellation] CancellationToken token = default)
        {
            await Task.CompletedTask;
            for (int i = 1; i <= count; i++)
            {
                token.ThrowIfCancellationRequested();
                yield return new Dictionary<string, object?>
                {
                    ["parcelNumber"] = $"NAC-STRESS-{i:D5}",
                    ["district"] = "الحي السكني السابع — R7",
                    ["developer"] = i % 10 == 0 ? "=EVIL_INJECT()" : "شركة العاصمة",
                    ["landUse"] = "سكني",
                    ["category"] = "transacted",
                    ["areaSqM"] = 4200.8335,
                    ["areaFeddan"] = 1.0,
                    ["licenseStatusLabel"] = "مرخصة (1)",
                    ["healthScore"] = 85,
                    ["colorBand"] = "Green"
                };
            }
        }

        var totals = new Dictionary<string, object?>
        {
            ["areaSqM"] = rowCount * 4200.8335,
            ["areaFeddan"] = (double)rowCount
        };

        GC.Collect();
        var memBefore = GC.GetTotalMemory(true);

        await using var ms = new MemoryStream();
        await exporter.WriteWorkbookAsync(
            "ACUD_10K_Test",
            ExportTokenManager.ParcelColumns,
            GenerateRows(rowCount),
            totals,
            arabic: true,
            ms,
            CancellationToken.None);

        var memAfter = GC.GetTotalMemory(false);
        var memDeltaMb = (memAfter - memBefore) / (1024.0 * 1024.0);
        Assert.True(memDeltaMb < 96.0, $"Streaming SAX workbook exceeded memory ceiling: {memDeltaMb:F2} MB");

        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true);
        var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml");
        Assert.NotNull(sheetEntry);

        await using var xmlStream = sheetEntry!.Open();
        var doc = XDocument.Load(xmlStream);
        XNamespace ss = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        var sheetView = doc.Descendants(ss + "sheetView").FirstOrDefault();
        Assert.NotNull(sheetView);
        Assert.Equal("1", sheetView!.Attribute("rightToLeft")?.Value);

        var rows = doc.Descendants(ss + "row").ToList();
        Assert.Equal(rowCount + 2, rows.Count); // Header + 10,000 rows + Grand Total footer

        var injectedRowXml = rows[10].ToString();
        Assert.Contains("'=EVIL_INJECT()", injectedRowXml);

        var totalsRowXml = rows.Last().ToString();
        Assert.Contains("الإجمالي الكلي", totalsRowXml);
    }
}
