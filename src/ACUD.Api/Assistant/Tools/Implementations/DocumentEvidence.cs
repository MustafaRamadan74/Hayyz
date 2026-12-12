using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Controllers;
using ACUD.Data;
using ACUD.Api.Assistant.Tools.Common;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

public sealed partial class DocumentEvidence(DocumentStore store, IHttpClientFactory clients, ACUDDbContext db)
{
    private const int MaxFileBytes = 5 * 1024 * 1024;
    private static readonly HashSet<string> Ignored = ["عايز", "ممكن", "المعلومة", "معلومة", "الحقيقية", "ايه", "ما", "هو", "هي", "اعرف", "جيب", "هات", "اطبع", "فين", "جوه", "جوة", "داخل", "فايل", "فايلين", "الأول", "التاني", "شرح", "ملف", "المستند", "المستندات", "ملفات", "الملف", "القطعه", "قطعه", "مذكور", "مكتوب", "النص", "نص", "من", "علي", "عن", "اللي", "the", "what", "from", "document", "file", "inside", "parcel", "show", "contained", "does", "according", "quote"];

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

    private static readonly MemoryCache TextIndex = new(new MemoryCacheOptions { SizeLimit = 12_000_000 });

    public static bool IsContentQuestion(string question) =>
        (Reference().IsMatch(question) && (ContentLocation().IsMatch(question) || FileAttribute().IsMatch(question) || ContentTask().IsMatch(question)))
        || (Cv().IsMatch(question) && ContentTask().IsMatch(question))
        || (Reference().IsMatch(question) && Regex.IsMatch(question, @"(?:فايلين|ملفين|two files|two documents).*(?:شبه|شرح|about|similar)", RegexOptions.IgnoreCase));

    public static bool IsDocumentFollowup(string question) => ContentTask().IsMatch(question)
        || Regex.IsMatch(question, @"(?:منه|منها|جواه|فيه|فيها|داخلها|inside it|in that|its area|its date|its deadline)", RegexOptions.IgnoreCase);

    public static bool NamesAFile(string question) => Regex.IsMatch(question, @"\.(?:pdf|docx|xlsx|txt|csv)\b|(?:فايل|ملف|document|file)\s+(?:جديد|آخر|اخر|new|another)", RegexOptions.IgnoreCase);

    public static bool IsReferenceToPrevious(string question) => Regex.IsMatch(question,
        @"(?:جواه|جواها|اسمها|رقمه|رقمها|الملف ده|الملف دا|الملف السابق|نفس الملف|منه|منها|that (?:file|document)|its|his|her)", RegexOptions.IgnoreCase);

    internal sealed record Passage(string Location, string Text);

    internal async Task<Passage[]> ReadAsync(Guid actor, AssistantDocumentItem item, CancellationToken token)
    {
        if (!item.CanOpen) return [];
        var indexedPages = await db.Database.SqlQuery<IndexedPage>($"""
            SELECT page_number AS "Number",page_label AS "Label",extracted_text AS "Text"
            FROM docs.document_text_index WHERE document_id={item.DocumentId} AND version_no={item.VersionNo}
            ORDER BY page_number
            """).ToListAsync(token);
        if (indexedPages.Count > 0) return PagePassages(indexedPages, item.FileExtension);

        if (item.SizeBytes > MaxFileBytes) return [];
        var key = (item.DocumentId, item.VersionNo, item.ContentDigest);
        if (TextIndex.TryGetValue<Passage[]>(key, out var indexed)) return indexed ?? [];

        var file = item.SourceType switch
        {
            "feature_document" when item.FeatureId is Guid feature =>
                await store.ReadVersionContentAsync(feature, item.DocumentId, item.VersionNo, actor, token),
            "planning_cad_source" => await ReadPlanningAsync(actor, item.DocumentId, item.VersionNo, token),
            _ => null
        };
        if (file is null || file.Content.Length > MaxFileBytes) return [];

        var ext = Path.GetExtension(file.OriginalFilename).ToLowerInvariant();
        using var documentReader = clients.CreateClient("shapefile-reader");
        if (documentReader.BaseAddress is not null)
        {
            using var source = new ByteArrayContent(file.Content);
            using var response = await documentReader.PostAsync("/extract-text?filename=" + Uri.EscapeDataString(file.OriginalFilename), source, token);
            if (response.IsSuccessStatusCode)
            {
                var decoded = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token);
                var pages = decoded.GetProperty("pages").EnumerateArray().Select(page => new IndexedPage(
                    page.GetProperty("page").GetInt32(), page.GetProperty("label").GetString(), page.GetProperty("text").GetString() ?? ""));
                return PagePassages(pages, ext);
            }
        }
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
        var passages = Passages(data).Take(12_000).ToArray();
        if (passages.Length > 0)
            TextIndex.Set(key, passages, new MemoryCacheEntryOptions {
                Size = passages.Sum(passage => 64L + passage.Text.Length * 2L),
                SlidingExpiration = TimeSpan.FromMinutes(25)
            });
        return passages;
    }

    private sealed record IndexedPage(int Number, string? Label, string Text);

    private static Passage[] PagePassages(IEnumerable<IndexedPage> pages, string extension) =>
        pages.SelectMany(page => Lines(page.Text).Select(line => new Passage(
            page.Label ?? $"{extension.TrimStart('.').ToUpperInvariant()} · {page.Number}", line))).ToArray();

    private Task<DocumentContent?> ReadPlanningAsync(Guid actor, Guid document, int version, CancellationToken token) =>
        db.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.content AS "Content"
            FROM docs.documents d JOIN docs.document_versions v USING (document_id)
            LEFT JOIN operations.ticket_sources ts ON ts.document_id=v.document_id AND ts.version_no=v.version_no
            LEFT JOIN operations.tickets t ON t.ticket_id=ts.ticket_id
            WHERE d.document_id={document} AND v.version_no={version} AND d.context='planning'
                AND operations.version_available(v.document_id,v.version_no)
                AND (v.uploaded_by={actor} OR (t.ticket_id IS NOT NULL AND operations.can_open(t.ticket_id,{actor}))
                    OR EXISTS (SELECT FROM auth.effective_grants g WHERE g.user_id={actor}
                        AND g.layer_id=coalesce(t.layer_id,'cp_parcel')
                        AND g.action IN ('ReadSource','UploadPlanningSource','ProposeEdit','Review')))
            LIMIT 1
            """).SingleOrDefaultAsync(token);

    internal static int MatchScore(AssistantDocumentItem file, Passage[] passages, string question)
    {
        var text = string.Join("\n", passages.Select(p => p.Text));
        var title = file.OriginalFilename + " " + file.Title;
        var score = 4 * Words(title).Distinct().Intersect(Words(question)).Count()
            + Words(text).Distinct().Intersect(Words(question)).Count();
        if (question.Contains(file.OriginalFilename, StringComparison.OrdinalIgnoreCase)) score += 100;
        if (Cv().IsMatch(question) && (Cv().IsMatch(title) || Cv().IsMatch(text) || (Phone().IsMatch(text) && text.Contains("experience", StringComparison.OrdinalIgnoreCase)))) score += 14;
        return score;
    }

    internal static string IndexTerms(string question) => string.Join(" OR ", Word().Matches(question)
        .Select(word => word.Value.ToLowerInvariant()).Where(word => !Ignored.Contains(word))
        .Distinct().Take(24));

    internal static bool WantsPhone(string question) => Regex.IsMatch(question, @"(?:تليفون|تلفون|هاتف|موبايل|جوال|رقمه|phone|mobile)", RegexOptions.IgnoreCase);
    internal static bool WantsName(string question) => Regex.IsMatch(question, @"(?:اسم الشخص|اسم المهندس|اسمه|اسم كامل|اسمه الكامل|full name|person.s name|name and)", RegexOptions.IgnoreCase);
    internal static bool WantsFrequency(string question) => Regex.IsMatch(question, @"(?:أكثر كلمة|اكتر كلمه|أكتر كلمة|تكرار|تكررت|most frequent|most common|word frequency)", RegexOptions.IgnoreCase);

    internal static bool WantsAnalysis(string question) => Reference().IsMatch(question) && Regex.IsMatch(question,
        @"(?:حل[ّ]?ل|لخ[ّ]?ص|استنتج|قارن|تحليل|ملخص|\banaly[sz]e\b|\bsummari[sz]e\b|\bcompare\b)", RegexOptions.IgnoreCase);

    internal static Passage? RequestedPhone(Passage[] passages) =>
        passages.FirstOrDefault(p => Phone().IsMatch(p.Text) && Regex.IsMatch(p.Text, @"phone|mobile|tel|هاتف|تليفون|موبايل", RegexOptions.IgnoreCase))
        ?? passages.FirstOrDefault(p => Phone().IsMatch(p.Text));

    internal static Passage? RequestedName(Passage[] passages)
    {
        var labeled = passages.FirstOrDefault(p => Regex.IsMatch(p.Text, @"^(?:full name|name|الاسم(?: الكامل)?)\s*[:：]", RegexOptions.IgnoreCase));
        if (labeled is not null) return labeled;
        var roleIndex = Array.FindIndex(passages, p => Regex.IsMatch(p.Text, @"GIS Engineer|مهندس نظم المعلومات", RegexOptions.IgnoreCase));
        return roleIndex is > 0 and <= 3 && Regex.IsMatch(passages[roleIndex - 1].Text, @"^\p{L}+(?:[ '\-]+\p{L}+){1,4}$")
            && !Cv().IsMatch(passages[roleIndex - 1].Text) ? passages[roleIndex - 1] : null;
    }

    internal static string PhoneValue(Passage passage) => Phone().Match(passage.Text).Value.Trim();
    internal static (string Word, int Count)[] WordFrequency(Passage[] passages) =>
        FrequencyToken().Matches(string.Join(" ", passages.Select(p => p.Location.Contains(" · ") && !p.Location.StartsWith("PDF · ", StringComparison.Ordinal)
            ? string.Join(" ", p.Text.Split(" | ").Select(cell => cell[(cell.IndexOf(':' ) + 1)..])) : p.Text)).Normalize())
            .Select(match => Diacritics().Replace(match.Value.ToLowerInvariant(), ""))
            .Where(word => word.Length > 0)
            .GroupBy(word => word, StringComparer.Ordinal).Select(group => (Word: group.Key, Count: group.Count()))
            .OrderByDescending(item => item.Count).ThenBy(item => item.Word, StringComparer.Ordinal).Take(5).ToArray();

    [GeneratedRegex(@"(?:\bcv\b|curriculum vitae|r[ée]sum[ée]|سير[ةه]\s+ذاتي[ةه]|GIS\s+Engineer)", RegexOptions.IgnoreCase)] internal static partial Regex Cv();
    [GeneratedRegex(@"(?:تليفون|تلفون|موبايل|هاتف|جوال|رقمه|الاسم الكامل|اسم الشخص|اسمه|تكررت|تكرار|أكثر كلمة|اكتر كلمه|أكتر كلمة|phone|mobile|full name|most frequent|most common)", RegexOptions.IgnoreCase)] private static partial Regex ContentTask();
    [GeneratedRegex(@"(?<![\p{L}\d])\+?\d(?:[ ()\-]*\d){8,14}(?![\p{L}\d])")] private static partial Regex Phone();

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

    [GeneratedRegex(@"(?:فايل|ملف|مستند|مرفق|عقد|رخصة|خطاب|pdf|excel|xlsx|csv|docx|document|file|attachment|contract)", RegexOptions.IgnoreCase)] private static partial Regex Reference();
    [GeneratedRegex(@"(?:جوه|جوة|داخل|مذكور|مكتوب|اقرا|اقرأ|استشهد|حل[ّ]?ل|لخ[ّ]?ص|استنتج|قارن|تحليل|ملخص|نص\s+(?:الملف|البند|السطر|العقد)|inside|according to|quote|stated|extract|analy[sz]e|summari[sz]e|compare)", RegexOptions.IgnoreCase)] private static partial Regex ContentLocation();
    [GeneratedRegex(@"(?:مساح[هة]|مد[هة]|ميعاد|موعد|تاريخ|قيم[هة]|مبلغ|رقم|اسم|شرط|بند)\b[^؟.]{0,60}\b(?:في|بـ|حسب|من)\s+(?:ال)?(?:فايل|ملف|مستند|مرفق|عقد|رخص[هة]|خطاب)|(?:amount|date|deadline|clause|area)\b[^?.]{0,60}\b(?:in|from)\s+(?:the\s+)?(?:file|document|contract)", RegexOptions.IgnoreCase)] private static partial Regex FileAttribute();
    [GeneratedRegex(@"\b[A-Z]{1,8}(?:-[A-Z0-9]+)+\b", RegexOptions.IgnoreCase)] private static partial Regex ReferenceCode();
    [GeneratedRegex(@"[\p{L}\p{M}]+")] private static partial Regex FrequencyToken();
    [GeneratedRegex(@"\p{L}{2,}")] private static partial Regex Word();
    [GeneratedRegex(@"[\u064B-\u065F\u0670\u0640]")] private static partial Regex Diacritics();
    [GeneratedRegex(@"(?<=[.؛؟])\s+")] private static partial Regex SentenceBreak();
}
