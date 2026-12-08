using System.Globalization;
using System.IO.Compression;
using System.Text;
using ExcelDataReader;
using ACUD.Data;
using Microsoft.VisualBasic.FileIO;

namespace ACUD.Api;

internal static class SheetFileReader
{
    public const int FileLimit = 2 * 1024 * 1024;

    static SheetFileReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static (string? Worksheet, List<StagedSheetInput> Rows) Read(Stream stream, string extension,
        string sourceKey, string? worksheet)
    {
        if (extension == ".csv")
        {
            if (worksheet is not null) throw new InvalidDataException("CSV files do not have worksheet names.");
            using var csv = new TextFieldParser(stream, new UTF8Encoding(false, true), detectEncoding: true);
            csv.SetDelimiters(",");
            csv.HasFieldsEnclosedInQuotes = true;
            csv.TrimWhiteSpace = false;
            var headers = csv.ReadFields() ?? throw new InvalidDataException("A header row is required.");
            return (null, ReadRows(headers, sourceKey, () => csv.EndOfData ? null : csv.ReadFields()));
        }
        if (extension != ".xlsx") throw new InvalidDataException("Upload a CSV or XLSX file.");

        // Bound the materialized workbook before the reader opens shared strings or worksheets.
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            RequireBoundedWorkbook(zip);
        stream.Position = 0;
        using var excel = ExcelReaderFactory.CreateOpenXmlReader(stream);
        while (worksheet is not null && !string.Equals(worksheet, excel.Name, StringComparison.Ordinal))
            if (!excel.NextResult()) throw new InvalidDataException("The selected worksheet was not found.");
        var name = excel.Name;
        if (!excel.Read()) throw new InvalidDataException("A header row is required.");
        if (excel.FieldCount > 50) throw new InvalidDataException("At most 50 columns are allowed.");
        string?[] CurrentRow() => Enumerable.Range(0, excel.FieldCount)
            .Select(i => Convert.ToString(excel.GetValue(i), CultureInfo.InvariantCulture)).ToArray();
        return (name, ReadRows(CurrentRow(), sourceKey, () => excel.Read() ? CurrentRow() : null));
    }

    internal static void RequireBoundedWorkbook(ZipArchive zip)
    {
        const long limit = 20L * 1024 * 1024;
        if (zip.Entries.Count > 300 || zip.Entries.Any(entry => entry.Length > limit)
            || zip.Entries.Sum(entry => entry.Length) > limit)
            throw new InvalidDataException("The expanded workbook is too large.");
    }

    private static List<StagedSheetInput> ReadRows(string?[] headerRow, string sourceKey, Func<string?[]?> next)
    {
        var headers = headerRow.Select(name => name?.Trim() ?? "").ToArray();
        if (headers.Length is 0 or > 50 || headers.Any(name => name.Length is 0 or > 100)
            || headers.Distinct(StringComparer.Ordinal).Count() != headers.Length)
            throw new InvalidDataException("Specify up to 50 unique, nonblank column names.");
        var key = Array.IndexOf(headers, sourceKey);
        if (key < 0) throw new InvalidDataException("The selected key column is missing.");
        var rows = new List<StagedSheetInput>();
        for (var rowNo = 2; next() is { } row; rowNo++)
        {
            if (rowNo > 1001 || row.Length > headers.Length || row.Any(value => value is { Length: > 4000 }))
                throw new InvalidDataException("At most 1,000 rows are allowed, with cells up to 4,000 characters.");
            var match = key < row.Length ? row[key]?.Trim() : null;
            var values = headers.Select((column, i) => (column, value: i < row.Length ? row[i] : null))
                .ToDictionary(pair => pair.column, pair => pair.value, StringComparer.Ordinal);
            rows.Add(new StagedSheetInput(rowNo, string.IsNullOrEmpty(match) ? null : match, values));
        }
        if (rows.Count == 0) throw new InvalidDataException("At least one data row is required.");
        return rows;
    }
}
