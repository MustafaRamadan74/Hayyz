using System.Text.RegularExpressions;
using ACUD.Data;
using ACUD.Api.Assistant.Tools.Common;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

public sealed partial class DocumentEvidence(IHttpClientFactory clients, ACUDDbContext db)
{
    internal const int MaxFileBytes = 5 * 1024 * 1024;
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

    public static bool IsContentQuestion(string question) =>
        (Reference().IsMatch(question) && (ContentLocation().IsMatch(question) || FileAttribute().IsMatch(question) || ContentTask().IsMatch(question)))
        || (Cv().IsMatch(question) && ContentTask().IsMatch(question))
        || (Reference().IsMatch(question) && Regex.IsMatch(question, @"(?:فايلين|ملفين|two files|two documents).*(?:شبه|شرح|about|similar)", RegexOptions.IgnoreCase));

    public static bool IsDocumentFollowup(string question) => ContentTask().IsMatch(question) || IsReferenceToPrevious(question)
        || Regex.IsMatch(question, @"(?:منه|منها|جواه|فيه|فيها|داخلها|inside it|in that|its area|its date|its deadline)", RegexOptions.IgnoreCase);

    public static bool IsReferenceToPrevious(string question) => Regex.IsMatch(question,
        @"(?:جواه|جواها|اسمها|رقمه|رقمها|الملف ده|الملف دا|الملف السابق|نفس الملف|لخ[ّ]?صه(?:ولي)?|ترجمه(?:ولي)?|اقرأه|منه|منها|\b(?:that (?:file|document)|(?:summari[sz]e|translate|read) it|its|his|her)\b)", RegexOptions.IgnoreCase);

    internal sealed record Passage(string Location, string Text);

    internal static bool SupportsText(string extension) =>
        extension is ".pdf" or ".docx" or ".xlsx" or ".xls" or ".csv" or ".txt" or ".json" or ".geojson";

    internal static AssistantDocumentMedia? Media(string id, DocumentContent file)
    {
        ReadOnlySpan<byte> bytes = file.Content;
        var mime = Path.GetExtension(file.OriginalFilename).ToLowerInvariant() switch
        {
            ".pdf" when bytes.StartsWith("%PDF-"u8) => "application/pdf",
            ".png" when bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) => "image/png",
            ".jpg" or ".jpeg" when bytes.StartsWith(new byte[] { 255, 216, 255 }) => "image/jpeg",
            ".webp" when bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8) => "image/webp",
            _ => null
        };
        return mime is null ? null : new(id, file.OriginalFilename, mime, file.Content);
    }

    internal Task<DocumentContent?> ReadFileBytesAsync(Guid actor, AssistantDocumentItem item, CancellationToken token)
    {
        if (!item.CanOpen || item.SizeBytes > MaxFileBytes) return Task.FromResult<DocumentContent?>(null);
        var document = item.DocumentId;
        var version = item.VersionNo;
        return item.SourceType switch
        {
            "feature_document" when item.FeatureId is Guid feature =>
                db.Database.SqlQuery<DocumentContent>($"""
                    SELECT v.original_filename AS "OriginalFilename",v.content_type AS "ContentType",v.content AS "Content"
                    FROM docs.document_versions v JOIN docs.feature_documents d USING(document_id)
                    JOIN gis.feature_registry f USING(feature_id)
                    WHERE d.feature_id={feature} AND v.document_id={document} AND v.version_no={version}
                      AND NOT f.archived AND v.content IS NOT NULL AND v.size_bytes<={MaxFileBytes}
                      AND docs.feature_has_grant(d.feature_id,{actor},'View')
                      AND docs.can_open_feature_version(d.feature_id,v.document_id,v.version_no,{actor})
                    """).SingleOrDefaultAsync(token),
            "planning_cad_source" => ReadPlanningAsync(actor, document, version, token),
            "message_attachment" => db.Database.SqlQuery<DocumentContent>($"""
                SELECT v.original_filename AS "OriginalFilename",v.content_type AS "ContentType",v.content AS "Content"
                FROM chat.message_document_versions m
                JOIN docs.document_versions v USING(document_id,version_no)
                WHERE v.document_id={document} AND v.version_no={version} AND v.size_bytes<={MaxFileBytes}
                  AND v.content IS NOT NULL
                  AND EXISTS (SELECT FROM chat.members member JOIN auth.users u ON u."Id"=member.user_id
                      WHERE member.conversation_id=m.conversation_id AND member.user_id={actor} AND u."IsActive")
                """).SingleOrDefaultAsync(token),
            _ => Task.FromResult<DocumentContent?>(null)
        };
    }

    internal async Task<DocumentTextExtractor.Page[]> ReadPagesAsync(AssistantDocumentItem item, DocumentContent file, CancellationToken token)
    {
        if (!SupportsText(item.FileExtension)) return [];
        var indexed = await db.Database.SqlQuery<IndexedPage>($"""
            SELECT page_number AS "Number",coalesce(page_label,'') AS "Label",extracted_text AS "Text"
            FROM docs.document_text_index WHERE document_id={item.DocumentId} AND version_no={item.VersionNo}
            ORDER BY page_number
            """).ToListAsync(token);
        if (indexed.Count > 0)
            return indexed.Select(page => new DocumentTextExtractor.Page(page.Number, page.Label.Length == 0 ? null : page.Label, page.Text)).ToArray();

        using var reader = clients.CreateClient("shapefile-reader");
        return (await DocumentTextExtractor.ExtractAsync(reader, file.OriginalFilename, file.Content, token)).Pages;
    }

    private sealed record IndexedPage(int Number, string Label, string Text);

    internal static Passage[] PagePassages(IEnumerable<DocumentTextExtractor.Page> pages, string extension) =>
        pages.SelectMany(page => Lines(page.Text).Select(line => new Passage(
            page.Label ?? $"{extension.TrimStart('.').ToUpperInvariant()} · {page.Number}", line))).ToArray();

    private Task<DocumentContent?> ReadPlanningAsync(Guid actor, Guid document, int version, CancellationToken token) =>
        db.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.content AS "Content"
            FROM docs.documents d JOIN docs.document_versions v USING (document_id)
            LEFT JOIN operations.ticket_sources ts ON ts.document_id=v.document_id AND ts.version_no=v.version_no
            LEFT JOIN operations.tickets t ON t.ticket_id=ts.ticket_id
            WHERE d.document_id={document} AND v.version_no={version} AND d.context='planning'
                AND v.content IS NOT NULL AND v.size_bytes<={MaxFileBytes}
                AND operations.version_available(v.document_id,v.version_no)
                AND t.source_type='planning' AND operations.covers(ts.ticket_id,{actor},'View')
                AND (operations.can_open(ts.ticket_id,{actor}) OR EXISTS (
                    SELECT FROM operations.accepted_sources a WHERE a.document_id=v.document_id AND a.version_no=v.version_no))
            LIMIT 1
            """).SingleOrDefaultAsync(token);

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
    [GeneratedRegex(@"(?:جوه|جوة|جواه|جواها|داخل|مذكور|مكتوب|اقرا|اقرأ|استشهد|حل[ّ]?ل|لخ[ّ]?ص|استنتج|قارن|ترجم|تحليل|ملخص|وقول(?:ي|لي)\s+فيه\s+(?:إيه|ايه)|نص\s+(?:الملف|البند|السطر|العقد)|inside|according to|quote|stated|extract|analy[sz]e|summari[sz]e|compare|\b(?:read|inspect|translate)\b)", RegexOptions.IgnoreCase)] private static partial Regex ContentLocation();
    [GeneratedRegex(@"(?:مساح[هة]|مد[هة]|ميعاد|موعد|تاريخ|قيم[هة]|مبلغ|رقم|اسم|شرط|بند)\b[^؟.]{0,60}\b(?:في|بـ|حسب|من)\s+(?:ال)?(?:فايل|ملف|مستند|مرفق|عقد|رخص[هة]|خطاب)|(?:amount|date|deadline|clause|area)\b[^?.]{0,60}\b(?:in|from)\s+(?:the\s+)?(?:file|document|contract)", RegexOptions.IgnoreCase)] private static partial Regex FileAttribute();
    [GeneratedRegex(@"\b[A-Z]{1,8}(?:-[A-Z0-9]+)+\b", RegexOptions.IgnoreCase)] private static partial Regex ReferenceCode();
    [GeneratedRegex(@"[\p{L}\p{M}]+")] private static partial Regex FrequencyToken();
    [GeneratedRegex(@"\p{L}{2,}")] private static partial Regex Word();
    [GeneratedRegex(@"[\u064B-\u065F\u0670\u0640]")] private static partial Regex Diacritics();
    [GeneratedRegex(@"(?<=[.؛؟])\s+")] private static partial Regex SentenceBreak();
}
