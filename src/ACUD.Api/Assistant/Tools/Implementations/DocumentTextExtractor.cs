using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using ExcelDataReader;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace ACUD.Api.Assistant.Tools.Implementations;

internal static class DocumentTextExtractor
{
    private const int MaxCharacters = 4 * 1024 * 1024;
    private const int MaxPages = 2_000;
    private const int MaxZipBytes = 64 * 1024 * 1024;
    internal sealed record Page(int Number, string? Label, string Text);
    internal sealed record Result(Page[] Pages, bool Retryable = false);
    private sealed record ReaderPayload(ReaderPage[] Pages);
    private sealed record ReaderPage(int Page, string? Label, string Text);

    internal static async Task<Result> ExtractAsync(HttpClient reader, string filename, byte[] bytes, CancellationToken token)
    {
        var retryable = false;
        if (reader.BaseAddress is not null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var body = new ByteArrayContent(bytes);
                using var response = await reader.PostAsync("/extract-text?filename=" + Uri.EscapeDataString(filename), body, timeout.Token);
                if (response.IsSuccessStatusCode)
                {
                    var output = await response.Content.ReadFromJsonAsync<ReaderPayload>(cancellationToken: timeout.Token);
                    var pages = Validate(output?.Pages?.Select(page => new Page(page.Page, page.Label, page.Text)) ?? []);
                    if (pages.Length > 0) return new(pages);
                }
                else
                {
                    retryable = response.StatusCode is not (HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge);
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested
                && ex is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidDataException)
            {
                retryable = true;
            }
        }

        try
        {
            var pages = Validate(ExtractLocally(filename, bytes, token));
            return new(pages, pages.Length == 0 && retryable);
        }
        catch (Exception ex) when (!token.IsCancellationRequested
            && ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            // Parsers expose different format errors. Report unreadable only after both readers have been tried.
            return new([], retryable);
        }
    }

    private static Page[] Validate(IEnumerable<Page> source)
    {
        var pages = new List<Page>();
        var count = 0;
        foreach (var page in source)
        {
            if (page.Number is < 1 or > MaxPages) throw new InvalidDataException("Document page limit exceeded.");
            if (string.IsNullOrWhiteSpace(page.Text)) continue;
            count += page.Text.Length;
            if (count > MaxCharacters) throw new InvalidDataException("Document text limit exceeded.");
            pages.Add(page with { Text = page.Text.Replace('\0', '\uFFFD') });
        }
        return pages.DistinctBy(page => page.Number).ToArray();
    }

    private static IEnumerable<Page> ExtractLocally(string filename, byte[] bytes, CancellationToken token)
    {
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        using var source = new MemoryStream(bytes);
        if (extension == ".pdf")
        {
            using var pdf = PdfDocument.Open(bytes);
            if (pdf.NumberOfPages > MaxPages) throw new InvalidDataException("Document page limit exceeded.");
            foreach (var page in pdf.GetPages())
            {
                token.ThrowIfCancellationRequested();
                yield return new(page.Number, null, ContentOrderTextExtractor.GetText(page));
            }
        }
        else if (extension == ".docx")
        {
            using var archive = new ZipArchive(source, ZipArchiveMode.Read);
            RequireBoundedArchive(archive);
            XNamespace ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var number = 0;
            foreach (var entry in archive.Entries.Where(part => part.FullName == "word/document.xml"
                || (part.FullName.StartsWith("word/header", StringComparison.Ordinal) || part.FullName.StartsWith("word/footer", StringComparison.Ordinal))
                    && part.FullName.EndsWith(".xml", StringComparison.Ordinal)).OrderBy(part => part.FullName != "word/document.xml"))
            {
                token.ThrowIfCancellationRequested();
                using var xml = XmlReader.Create(entry.Open(), new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxZipBytes, CloseInput = true
                });
                var doc = XDocument.Load(xml);
                yield return new(++number, null, string.Join('\n', doc.Descendants(ns + "p")
                    .Select(p => string.Concat(p.Descendants(ns + "t").Select(text => text.Value)))));
            }
        }
        else if (extension is ".xlsx" or ".xls")
        {
            if (extension == ".xlsx")
            {
                using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
                RequireBoundedArchive(archive);
                source.Position = 0;
            }
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using var workbook = ExcelReaderFactory.CreateReader(source);
            var number = 0;
            do
            {
                var text = new StringBuilder();
                while (workbook.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var cells = Enumerable.Range(0, workbook.FieldCount)
                        .Select(i => Convert.ToString(workbook.GetValue(i), CultureInfo.InvariantCulture)).ToArray();
                    var last = Array.FindLastIndex(cells, cell => !string.IsNullOrEmpty(cell));
                    if (last >= 0) text.AppendJoin('\t', cells.AsSpan(0, last + 1).ToArray()).AppendLine();
                    if (text.Length > MaxCharacters) throw new InvalidDataException("Document text limit exceeded.");
                }
                yield return new(++number, workbook.Name, text.ToString());
            } while (workbook.NextResult());
        }
        else if (extension is ".csv" or ".txt" or ".json" or ".geojson")
        {
            var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            if (extension is ".json" or ".geojson")
            {
                using var json = JsonDocument.Parse(text);
            }
            yield return new(1, null, text);
        }
    }

    private static void RequireBoundedArchive(ZipArchive archive)
    {
        if (archive.Entries.Count > 10_000 || archive.Entries.Sum(entry => entry.Length) > MaxZipBytes)
            throw new InvalidDataException("Expanded document limit exceeded.");
    }
}
