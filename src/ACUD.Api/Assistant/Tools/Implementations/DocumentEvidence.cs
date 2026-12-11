using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Controllers;
using ACUD.Data;

namespace ACUD.Api.Assistant.Tools.Implementations;

public sealed partial class DocumentEvidence(DocumentStore store, IHttpClientFactory clients)
{
    private const int MaxFileBytes = 5 * 1024 * 1024;
    private static readonly HashSet<string> Ignored = ["عايز", "ممكن", "المعلومة", "معلومة", "الحقيقية", "ايه", "ما", "هو", "هي", "اعرف", "جيب", "هات", "اطبع", "فين", "جوه", "جوة", "داخل", "ملف", "المستند", "المستندات", "ملفات", "الملف", "القطعه", "قطعه", "مذكور", "مكتوب", "النص", "نص", "من", "علي", "عن", "اللي", "the", "what", "from", "document", "file", "inside", "parcel", "show", "contained", "does", "according", "quote"];

    private static readonly Dictionary<string, string> FieldNames = new(StringComparer.Ordinal)
    {
        ["مساحه"] = "area", ["مساحتها"] = "area", ["مساحته"] = "area", ["area"] = "area", ["sqm"] = "area",
        ["تخصيص"] = "allocation", ["allocation"] = "allocation",
        ["تسليم"] = "handover", ["استلام"] = "handover", ["handover"] = "handover", ["delivery"] = "handover",
        ["مده"] = "duration", ["duration"] = "duration", ["period"] = "duration",
        ["تنفيذ"] = "execution", ["execution"] = "execution", ["implementation"] = "execution",
        ["تاريخ"] = "date", ["موعد"] = "date", ["ميعاد"] = "date", ["date"] = "date", ["deadline"] = "date",
        ["قيمه"] = "amount", ["مبلغ"] = "amount", ["amount"] = "amount", ["price"] = "amount",
        ["ترخيص"] = "license", ["رخصه"] = "license", ["license"] = "license", ["licence"] = "license"
    };

    public static bool IsContentQuestion(string question) => Reference().IsMatch(question) && (ContentLocation().IsMatch(question) || FileAttribute().IsMatch(question));

    internal sealed record Passage(string Location, string Text);

    internal async Task<Passage[]> FindAsync(Guid actor, Guid feature, Guid document, int version, string question, CancellationToken token)
    {
        var file = await store.ReadVersionContentAsync(feature, document, version, actor, token);
        if (file is null || file.Content.Length > MaxFileBytes) return [];

        var ext = Path.GetExtension(file.OriginalFilename).ToLowerInvariant();
        JsonElement data;
        if (ext == ".pdf")
        {
            using var client = clients.CreateClient("parcel-pdf");
            if (client.BaseAddress is null) return [];
            using var body = new ByteArrayContent(file.Content);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            using var response = await client.PostAsync("/extract-text", body, token);
            if (!response.IsSuccessStatusCode) return [];
            data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token);
        }
        else
        {
            data = JsonSerializer.SerializeToElement(await FeatureDocumentsController.InspectContentAsync(file.OriginalFilename, file.ContentType, file.Content, token));
        }
        return Rank(Passages(data), question);
    }

    private static IEnumerable<Passage> Passages(JsonElement data)
    {
        if (data.TryGetProperty("pages", out var pages))
        {
            foreach (var page in pages.EnumerateArray())
            {
                var location = page.GetProperty("page").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture);
                foreach (var text in Lines(page.GetProperty("text").GetString())) yield return new($"PDF · {location}", text);
            }
        }
        if (data.TryGetProperty("paragraphs", out var paragraphs))
        {
            var index = 0;
            foreach (var paragraph in paragraphs.EnumerateArray())
                yield return new($"¶ {++index}", paragraph.GetString() ?? "");
        }
        if (data.TryGetProperty("text", out var raw))
        {
            var index = 0;
            foreach (var line in Lines(raw.GetString())) yield return new($"L{++index}", line);
        }
        if (!data.TryGetProperty("sheets", out var sheets)) yield break;
        foreach (var sheet in sheets.EnumerateArray())
        {
            var headers = sheet.GetProperty("columns").EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
            var rowIndex = 1;
            foreach (var row in sheet.GetProperty("rows").EnumerateArray())
            {
                var cells = row.EnumerateArray().Select((value, i) => value.ValueKind == JsonValueKind.String && i < headers.Length
                    ? $"{headers[i]}: {value.GetString()}" : null).Where(cell => cell is not null);
                yield return new($"{sheet.GetProperty("name").GetString()} · {++rowIndex}", string.Join(" | ", cells));
            }
        }
    }

    private static IEnumerable<string> Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(line => line.Length <= 550 ? new[] { line } : SentenceBreak().Split(line));

    internal static Passage[] Rank(IEnumerable<Passage> passages, string question)
    {
        var terms = Words(ReferenceCode().Replace(question, " ")).Distinct().Take(24).ToArray();
        if (terms.Length == 0) return [];
        return passages.Take(3000).Select(p =>
        {
            var words = Words(p.Text).ToHashSet();
            if (Regex.IsMatch(p.Text, @"\d[\d.,]*\s*(?:sq\.?\s*m|m²|م²|متر مربع)", RegexOptions.IgnoreCase)) words.Add("area");
            var matched = terms.Count(term => words.Contains(term));
            return (Passage: p, Score: matched);
        }).Where(item => item.Score > 0).OrderByDescending(item => item.Score)
            .ThenBy(item => item.Passage.Text.Length).Select(item => item.Passage with
            { Text = item.Passage.Text.Length <= 650 ? item.Passage.Text : item.Passage.Text[..650] + "…" })
            .DistinctBy(p => p.Text).Take(2).ToArray();
    }

    private static IEnumerable<string> Words(string value) => Word().Matches(Diacritics().Replace(value.ToLowerInvariant(), "")
        .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه'))
        .Select(m => m.Value).Where(word => !Ignored.Contains(word))
        .Select(word => word.Length > 4 && word.StartsWith("ال", StringComparison.Ordinal) ? word[2..] : word)
        .Where(word => !Ignored.Contains(word))
        .Select(word => FieldNames.GetValueOrDefault(word, word));

    [GeneratedRegex(@"(?:ملف|مستند|مرفق|عقد|رخصة|خطاب|pdf|excel|xlsx|csv|docx|document|file|attachment|contract)", RegexOptions.IgnoreCase)] private static partial Regex Reference();
    [GeneratedRegex(@"(?:جوه|جوة|داخل|مذكور|مكتوب|اقرا|اقرأ|استشهد|نص\s+(?:الملف|البند|السطر|العقد)|inside|according to|quote|stated|extract)", RegexOptions.IgnoreCase)] private static partial Regex ContentLocation();
    [GeneratedRegex(@"(?:مساح[هة]|مد[هة]|ميعاد|موعد|تاريخ|قيم[هة]|مبلغ|رقم|اسم|شرط|بند)\b[^؟.]{0,60}\b(?:في|بـ|حسب|من)\s+(?:ال)?(?:ملف|مستند|مرفق|عقد|رخص[هة]|خطاب)|(?:amount|date|deadline|clause|area)\b[^?.]{0,60}\b(?:in|from)\s+(?:the\s+)?(?:file|document|contract)", RegexOptions.IgnoreCase)] private static partial Regex FileAttribute();
    [GeneratedRegex(@"\b[A-Z]{1,8}(?:-[A-Z0-9]+)+\b", RegexOptions.IgnoreCase)] private static partial Regex ReferenceCode();
    [GeneratedRegex(@"\p{L}{2,}")] private static partial Regex Word();
    [GeneratedRegex(@"[\u064B-\u065F\u0670\u0640]")] private static partial Regex Diacritics();
    [GeneratedRegex(@"(?<=[.؛؟])\s+")] private static partial Regex SentenceBreak();
}
