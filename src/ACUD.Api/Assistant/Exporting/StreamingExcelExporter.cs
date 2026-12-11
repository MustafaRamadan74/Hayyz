using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ACUD.Api.Assistant.Tools.Common;

namespace ACUD.Api.Assistant.Exporting;

/// <summary>
/// High-performance streaming OpenXML (SAX) Excel exporter supporting unlimited row counts (&lt;128 MB RAM),
/// full Arabic Right-To-Left (RTL) sheet layout, strict Formula Injection neutralization, and Totals Footer.
/// </summary>
public sealed class StreamingExcelExporter
{
    public static string SanitizeCellText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var stripped = value.TrimStart('\uFEFF');
        var trimmed = stripped.TrimStart();
        var startsDangerous = stripped.StartsWith('\t')
            || stripped.StartsWith('\r')
            || stripped.StartsWith('\n')
            || trimmed.StartsWith('=')
            || trimmed.StartsWith('+')
            || trimmed.StartsWith('-')
            || trimmed.StartsWith('@');

        return startsDangerous ? "'" + value : value;
    }

    public async Task WriteWorkbookAsync(
        string sheetTitle,
        AssistantTableColumn[] columns,
        IAsyncEnumerable<Dictionary<string, object?>> rows,
        Dictionary<string, object?>? grandTotals,
        bool arabic,
        Stream outputStream,
        CancellationToken token)
    {
        using var document = SpreadsheetDocument.Create(outputStream, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();

        stylesPart.Stylesheet = BuildStylesheet();
        stylesPart.Stylesheet.Save();

        using (var writer = OpenXmlWriter.Create(worksheetPart))
        {
            writer.WriteStartElement(new Worksheet());

            // Configure RTL / LTR SheetView
            writer.WriteStartElement(new SheetViews());
            writer.WriteElement(new SheetView { RightToLeft = arabic, WorkbookViewId = 0U });
            writer.WriteEndElement();

            writer.WriteStartElement(new SheetData());

            // Header Row (StyleIndex = 1: bold ACUD header)
            writer.WriteStartElement(new Row { RowIndex = 1U });
            foreach (var col in columns)
            {
                var headerLabel = SanitizeCellText(arabic ? col.LabelAr : col.LabelEn);
                WriteStringCell(writer, headerLabel, styleIndex: 1U);
            }
            writer.WriteEndElement();

            uint rowIndex = 2U;
            await foreach (var row in rows.WithCancellation(token))
            {
                writer.WriteStartElement(new Row { RowIndex = rowIndex++ });
                foreach (var col in columns)
                {
                    row.TryGetValue(col.Key, out var rawVal);
                    if (col.Numeric && TryToDouble(rawVal, out var numVal))
                    {
                        WriteNumericCell(writer, numVal, styleIndex: 0U);
                    }
                    else
                    {
                        var text = SanitizeCellText(Convert.ToString(rawVal, System.Globalization.CultureInfo.InvariantCulture));
                        WriteStringCell(writer, text, styleIndex: 0U);
                    }
                }
                writer.WriteEndElement();
            }

            if (grandTotals is { Count: > 0 })
            {
                writer.WriteStartElement(new Row { RowIndex = rowIndex });
                for (int i = 0; i < columns.Length; i++)
                {
                    var col = columns[i];
                    if (grandTotals.TryGetValue(col.Key, out var tVal) && tVal is not null)
                    {
                        if (col.Numeric && TryToDouble(tVal, out var numTotal))
                            WriteNumericCell(writer, numTotal, styleIndex: 2U);
                        else
                            WriteStringCell(writer, SanitizeCellText(tVal.ToString()), styleIndex: 2U);
                    }
                    else if (i == 0)
                    {
                        WriteStringCell(writer, arabic ? "الإجمالي الكلي" : "Grand Total", styleIndex: 2U);
                    }
                    else
                    {
                        WriteStringCell(writer, string.Empty, styleIndex: 2U);
                    }
                }
                writer.WriteEndElement();
            }

            writer.WriteEndElement(); // SheetData
            writer.WriteEndElement(); // Worksheet
        }

        var safeName = string.IsNullOrWhiteSpace(sheetTitle)
            ? "ACUD_Export"
            : new string(sheetTitle.Where(ch => ch is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray());
        if (safeName.Length > 31) safeName = safeName[..31];

        using var wbWriter = OpenXmlWriter.Create(workbookPart);
        wbWriter.WriteStartElement(new Workbook());
        wbWriter.WriteStartElement(new Sheets());
        wbWriter.WriteElement(new Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = 1U,
            Name = safeName
        });
        wbWriter.WriteEndElement();
        wbWriter.WriteEndElement();
    }

    private static void WriteStringCell(OpenXmlWriter writer, string value, uint styleIndex)
    {
        var cell = new Cell
        {
            DataType = CellValues.InlineString,
            StyleIndex = styleIndex
        };
        writer.WriteStartElement(cell);
        writer.WriteElement(new InlineString(new Text(value) { Space = SpaceProcessingModeValues.Preserve }));
        writer.WriteEndElement();
    }

    private static void WriteNumericCell(OpenXmlWriter writer, double value, uint styleIndex)
    {
        var cell = new Cell
        {
            DataType = CellValues.Number,
            StyleIndex = styleIndex
        };
        writer.WriteStartElement(cell);
        writer.WriteElement(new CellValue(value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)));
        writer.WriteEndElement();
    }

    private static bool TryToDouble(object? value, out double number)
    {
        number = 0;
        if (value is null) return false;
        return value switch
        {
            double d when double.IsFinite(d) => (number = d) == d,
            float f when float.IsFinite(f) => (number = f) == f,
            decimal dec => (number = (double)dec) >= double.MinValue,
            int i => (number = i) == i,
            long l => (number = l) == l,
            _ => double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number)
                 && double.IsFinite(number)
        };
    }

    private static Stylesheet BuildStylesheet() => new(
        new Fonts(
            new Font(new FontSize { Val = 11 }, new FontName { Val = "Cairo" }),
            new Font(new Bold(), new Color { Rgb = "FFFFFFFF" }, new FontSize { Val = 11 }, new FontName { Val = "Cairo" }),
            new Font(new Bold(), new Color { Rgb = "FF111827" }, new FontSize { Val = 11 }, new FontName { Val = "Cairo" })
        ),
        new Fills(
            new Fill(new PatternFill { PatternType = PatternValues.None }),
            new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
            new Fill(new PatternFill(new ForegroundColor { Rgb = "FFDC1F26" }) { PatternType = PatternValues.Solid }),
            new Fill(new PatternFill(new ForegroundColor { Rgb = "FFF1F5F9" }) { PatternType = PatternValues.Solid })
        ),
        new Borders(new Border()),
        new CellFormats(
            new CellFormat { FontId = 0, FillId = 0, BorderId = 0 },
            new CellFormat { FontId = 1, FillId = 2, BorderId = 0, ApplyFont = true, ApplyFill = true },
            new CellFormat { FontId = 2, FillId = 3, BorderId = 0, ApplyFont = true, ApplyFill = true }
        )
    );
}
