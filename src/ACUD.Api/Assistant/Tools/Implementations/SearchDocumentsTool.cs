using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Unified archive search across 4 real ACUD document stores:
/// 1) docs.feature_document_versions (PDF, images, Excel, Office docs linked to parcels)
/// 2) operations.ticket_sources (CAD / DWG / DXF / Planning universal intake)
/// 3) imports.jobs (Shapefiles / GeoJSON / GPKG / FileGDB archives)
/// 4) records.sheet_imports (Excel / CSV staged attribute sheets)
/// </summary>
public sealed class SearchDocumentsTool(ACUDDbContext db, DocumentEvidence evidence) : IAssistantTool
{
    public string Name => "search_documents";
    public string Description => "Search across all 4 official archive stores with permission gating on unapproved versions.";
    public JsonElement ParametersSchema => default;

    internal static string? FilenameQuery(string question) => FilenameTerms(question).FirstOrDefault();

    internal static bool AsksForVersions(string question) =>
        Regex.IsMatch(question, @"إصدار|اصدار|[اأ]حدث\s+نسخ|[اأ]خر\s+نسخ|نسخها|\bversions?\b", RegexOptions.IgnoreCase);

    internal static string[] FilenameTerms(string question)
    {
        var quoted = Regex.Matches(question, """(?:["«“])([^"»”]{2,200})(?:["»”])""");
        if (quoted.Count > 0 && Regex.IsMatch(question, @"(?:file|document|ملف|فايل|مستند)|\.[a-z]{2,7}\b", RegexOptions.IgnoreCase))
            return CleanTerms(quoted.Select(match => match.Groups[1].Value));
        var joinedNames = Regex.Matches(question,
            @"(?:اسم[هه]\s+|named\s+|called\s+)([\p{L}\p{N}][\p{L}\p{N}_.-]*)(?=\s*(?:واللي|و(?:اسم|ملف)|and\b|[,،?؟]|$))",
            RegexOptions.IgnoreCase);
        if (joinedNames.Count > 1) return CleanTerms(joinedNames.Select(match => match.Groups[1].Value));
        var fragment = Regex.Match(question, @"(?:جزء\s+من\s+اسم[هه]|اسمه\s+بيحتوي\s+على|(?:filename|name)\s+contains)\s*[:=]?\s*([\p{L}\p{N}_.-]+)", RegexOptions.IgnoreCase);
        if (fragment.Success) return CleanTerms([fragment.Groups[1].Value]);
        var precedingName = Regex.Match(question, @"(?<![\p{L}\p{N}])([\p{L}\p{N}_.-]+)\s+(?:ده|دا|هذا)\s+اسم\s+(?:ملف|فايل|مستند)");
        if (precedingName.Success) return CleanTerms([precedingName.Groups[1].Value]);
        var named = Regex.Match(question, @"(?:اسم\s+(?:ال)?(?:ملف|فايل|مستند)|(?:ملف|فايل|مستند)\s+(?:اللي\s+)?(?:اسمه|بعنوان)|(?:files?|filenames?|documents?)\s+(?:called|named|titled)|filename)\s*[:=]?\s*(?<name>[^؟?;\n]+)",
            RegexOptions.IgnoreCase);
        if (named.Success)
        {
            var phrase = Regex.Split(named.Groups["name"].Value,
                @"\s+(?:وقولي|وقل|واستخرج|واطلع|واقرأ|وجيب|وعايز|ومحتاج|and\s+(?:tell|extract|read|show|give)|what\s+is)\s+", RegexOptions.IgnoreCase)[0];
            if (phrase.Trim().Length >= 2) return CleanTerms(Regex.Split(phrase.Trim().TrimEnd('.'),
                @"\s*[,،]\s*|\s+(?:and|or|أو|و)\s+", RegexOptions.IgnoreCase));
        }
        if (joinedNames.Count == 1) return CleanTerms([joinedNames[0].Groups[1].Value]);
        var withExtension = Regex.Matches(question,
            @"(?<name>[\p{L}\p{N}_-][\p{L}\p{N}\p{M}_.-]*\.(?:pdf|docx?|xlsx?|pptx?|csv|txt|geojson|json|dwg|dxf|shp|zip|kml|gdb|gpkg|png|jpe?g|webp))\b",
            RegexOptions.IgnoreCase);
        return CleanTerms(withExtension.Select(match => match.Groups["name"].Value));
    }

    private static string[] CleanTerms(IEnumerable<string?> terms) => terms
        .Select(term => term?.Trim().Trim('"', '«', '»', '“', '”').TrimEnd('.'))
        .Where(term => term is { Length: >= 2 and <= 200 } && term.Any(char.IsLetterOrDigit))
        .Select(term => term!).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var rawQuery = (GetString(args, "query") ?? string.Empty).Trim();
        var parcelId = GetString(args, "parcel_id");
        var fileType = GetString(args, "file_type")?.Trim().ToLowerInvariant();
        var includeUnapproved = GetBool(args, "include_unapproved") ?? true;

        var question = context.RawQuestion ?? rawQuery;
        var normalized = Orchestration.FastPathDetector.NormalizeDigits(question);
        var explicitNames = FilenameTerms(question);
        var filenameTerms = explicitNames.Length > 0 ? explicitNames
            : args.ValueKind == JsonValueKind.Object && args.TryGetProperty("filename_terms", out var namedTerms)
                && namedTerms.ValueKind == JsonValueKind.Array
                ? CleanTerms(namedTerms.EnumerateArray().Where(term => term.ValueKind == JsonValueKind.String).Select(term => term.GetString()))
                : FilenameTerms(rawQuery);
        var versions = AsksForVersions(question);
        if (filenameTerms.Length > 0) fileType = null;
        var contentPrompt = explicitNames.Length == 0 ? question : Regex.Replace(question,
            @"(?:جزء\s+من\s+اسم[هه]|(?:ال)?(?:ملف|فايل|مستند)\s+(?:اللي\s+)?اسم[هه]|واللي\s+اسم[هه])(?=\s|$)",
            " ملف ", RegexOptions.IgnoreCase);
        var contentQuestion = DocumentEvidence.IsContentQuestion(contentPrompt);
        var inventoryOnly = explicitNames.Length > 0 && !contentQuestion &&
            Regex.IsMatch(question, @"(?:جزء\s+من\s+اسم[هه]|الملف\s+اللي\s+اسم[هه]|اسمه\s+بيحتوي\s+على|هاتهم|الأسماء\s+بس|\b(?:list|find|locate)\b|\b(?:filename|name)\s+contains\b|\bmetadata only\b)",
                RegexOptions.IgnoreCase);
        var readContent = GetBool(args, "read_content");
        var contentSearch = !versions && !inventoryOnly
            && (readContent == true || (contentQuestion && (filenameTerms.Length > 0 || readContent is null)));
        var targetText = normalized;
        foreach (var name in explicitNames)
            targetText = targetText.Replace(Orchestration.FastPathDetector.NormalizeDigits(name), " ", StringComparison.OrdinalIgnoreCase);
        var fullCode = Regex.Match(targetText, @"\b(?:NAC-(?:[A-Z0-9]+-)?\d{1,5}|CITY-[AB]-\d{1,5}|MU[\s-]?\d{1,5})\b", RegexOptions.IgnoreCase);
        var shortCode = Regex.Match(targetText, @"(?:قطعة|القطعة|parcel)\s*(?:(?:اللي\s+فيها\s+)?(?:رقم|no\.?|number|#)\s*)?(\d{1,5})(?![\d-])", RegexOptions.IgnoreCase);
        if (versions && !fullCode.Success && !shortCode.Success)
            parcelId = context.RequestedParcel ?? (context.LastToolName == Name ? null : context.ActiveParcelLabel);
        if (fullCode.Success) parcelId = fullCode.Value;
        else if (shortCode.Success) parcelId = shortCode.Groups[1].Value;

        var previousReference = DocumentEvidence.IsReferenceToPrevious(question);
        var useRecentDocuments = (contentSearch || versions) && explicitNames.Length == 0 && context.RequestedParcel is null
            && (context.LastToolName == Name || (versions && string.IsNullOrWhiteSpace(context.ActiveParcelLabel)))
            && !fullCode.Success && !shortCode.Success
            && (previousReference || versions || (string.IsNullOrWhiteSpace(parcelId) && rawQuery.Length == 0))
            && !Regex.IsMatch(question, @"كل الملفات|جميع الملفات|فايلين|ملفين|\b(?:archive|(?:(?:two|all|another|new)\s+(?:files?|documents?)))\b", RegexOptions.IgnoreCase);
        var previousDocuments = useRecentDocuments ? context.LastDocumentIds : [];
        if (useRecentDocuments)
        {
            filenameTerms = [];
            parcelId = null;
        }
        if (filenameTerms.Length == 0 && !useRecentDocuments && string.IsNullOrWhiteSpace(parcelId)
            && ((previousReference && context.LastToolName != Name) || versions))
            parcelId = context.ActiveParcelLabel;

        Guid? featureFilter = null;
        if (!string.IsNullOrWhiteSpace(parcelId))
        {
            var query = parcelId.Trim();
            var suffixOnly = Regex.IsMatch(query, @"^\d{1,5}$");
            var candidates = await db.Database.SqlQuery<ParcelCandidate>($"""
                SELECT p.feature_id AS "Id", p.label AS "Label" FROM catalog.feature_read p
                JOIN gis.feature_registry f USING(feature_id)
                WHERE p.layer_id='cp_parcel' AND NOT f.archived AND docs.feature_has_grant(p.feature_id,{actor},'View')
                  AND (p.feature_id::text={query} OR catalog.normalize_ar(p.label)=catalog.normalize_ar({query})
                     OR ({suffixOnly} AND p.label ~ '-[0-9]+$'
                         AND ltrim(substring(p.label from '[0-9]+$'),'0')=ltrim({query},'0')))
                ORDER BY p.label LIMIT 12
                """).ToArrayAsync(token);
            if (candidates.Length != 1)
            {
                var labels = string.Join("، ", candidates.Select(candidate => candidate.Label));
                return new ToolExecutionResult {
                    Status = candidates.Length == 0 ? "NotRegistered" : "NoEvidence", ToolName = Name, Mode = "document_content", SummaryFacts = new { Candidates = candidates.Length },
                    AnswerAr = candidates.Length == 0 ? "لم أجد قطعة مطابقة ضمن صلاحياتك." : $"الرقم يطابق أكثر من قطعة: {labels}. اكتب الكود الكامل.",
                    AnswerEn = candidates.Length == 0 ? "No exact matching parcel is available to you." : $"More than one parcel matches: {labels}. Give the full parcel code."
                };
            }

            featureFilter = candidates[0].Id;
            parcelId = candidates[0].Label;
        }
        if (versions && !useRecentDocuments && !featureFilter.HasValue && filenameTerms.Length == 0)
            return new ToolExecutionResult
            {
                ToolName = Name, Mode = "documents", Status = "NoEvidence", SummaryFacts = new { filesList = Array.Empty<object>() }, Documents = [],
                AnswerAr = "حدّد القطعة أو اسم الملف اللي عايز تعرف إصداراته.",
                AnswerEn = "Specify the parcel or filename whose versions you want to see."
            };

        var hasNames = filenameTerms.Length > 0;
        var filenameQuery = hasNames ? string.Join(" / ", filenameTerms) : null;
        var normSearch = hasNames || contentSearch || featureFilter.HasValue || useRecentDocuments || rawQuery.Length == 0 ? null : rawQuery;
        var textQuery = contentSearch && !hasNames && featureFilter is null && !useRecentDocuments
            ? DocumentEvidence.IndexTerms(rawQuery.Length == 0 ? question : rawQuery) : "";

        var rows = await db.Database.SqlQuery<UnifiedDocRow>($"""
            WITH all_docs AS (
                -- 1. Feature documents & versions
                SELECT
                    'feature_document'::text AS source_type,
                    v.document_id,
                    v.version_no,
                    v.feature_id::uuid AS feature_id,
                    coalesce(nullif(btrim(p.label), ''), v.feature_id::text) AS parcel_label,
                    v.title,
                    v.original_filename,
                    lower(coalesce(substring(v.original_filename FROM '\.[^.]+$'), nullif(d.file_extension, ''), '')) AS file_extension,
                    v.content_type,
                    v.size_bytes::bigint AS size_bytes, v.sha256_hex AS content_digest,
                    v.uploaded_at,
                    EXISTS (SELECT 1 FROM operations.accepted_sources a WHERE a.document_id = v.document_id AND a.version_no = v.version_no)
                        OR NOT EXISTS (SELECT 1 FROM operations.ticket_sources ts WHERE ts.document_id = v.document_id AND ts.version_no = v.version_no) AS approved,
                    docs.can_open_feature_version(v.feature_id, v.document_id, v.version_no, {actor}) AS can_open,
                    ('/api/v1/features/' || v.feature_id || '/documents/' || v.document_id || '/versions/' || v.version_no || '/preview') AS preview_url,
                    ('/api/v1/features/' || v.feature_id || '/documents/' || v.document_id || '/versions/' || v.version_no || '/download') AS download_url,
                    ('/api/v1/features/' || v.feature_id || '/documents/' || v.document_id || '/versions/' || v.version_no || '/inspect') AS inspect_url
                FROM docs.feature_document_versions v
                JOIN docs.documents d USING (document_id)
                JOIN catalog.feature_read p USING (feature_id)
                JOIN gis.feature_registry fr USING (feature_id)
                WHERE NOT fr.archived
                  AND docs.feature_has_grant(v.feature_id, {actor}, 'View')
                  AND docs.can_open_feature_version(v.feature_id, v.document_id, v.version_no, {actor})

                UNION ALL

                -- 2. Planning / Ticket CAD & Multi-Format Sources
                SELECT
                    'planning_cad_source'::text AS source_type,
                    d.document_id,
                    dv.version_no,
                    tf.feature_id,
                    coalesce(p.label, 'Master Plan') AS parcel_label,
                    d.title,
                    dv.original_filename,
                    lower(coalesce(substring(dv.original_filename FROM '\.[^.]+$'), nullif(d.file_extension, ''), '')) AS file_extension,
                    dv.content_type,
                    dv.size_bytes::bigint AS size_bytes, encode(dv.sha256,'hex') AS content_digest,
                    dv.uploaded_at,
                    EXISTS (SELECT 1 FROM operations.accepted_sources a WHERE a.document_id = d.document_id AND a.version_no = dv.version_no) AS approved,
                    operations.can_open(ts.ticket_id, {actor}) OR (
                        operations.covers(ts.ticket_id, {actor}, 'View')
                        AND EXISTS (SELECT 1 FROM operations.accepted_sources a WHERE a.document_id = d.document_id AND a.version_no = dv.version_no)
                    ) AS can_open,
                    ('/api/v1/planning/sources/' || d.document_id || '/versions/' || dv.version_no || '/preview') AS preview_url,
                    ('/api/v1/planning/sources/' || d.document_id || '/versions/' || dv.version_no || '/download') AS download_url,
                    ('/api/v1/planning/sources/' || d.document_id || '/versions/' || dv.version_no || '/inspect') AS inspect_url
                FROM operations.ticket_sources ts
                JOIN operations.tickets t USING (ticket_id)
                JOIN docs.documents d USING (document_id)
                JOIN docs.document_versions dv USING (document_id, version_no)
                LEFT JOIN LATERAL (
                    SELECT tf2.feature_id FROM operations.ticket_features tf2 WHERE tf2.ticket_id = ts.ticket_id AND ({featureFilter}::uuid IS NULL OR tf2.feature_id={featureFilter}) ORDER BY tf2.feature_id LIMIT 1
                ) tf ON true
                LEFT JOIN catalog.feature_read p ON p.feature_id = tf.feature_id
                WHERE t.source_type = 'planning' AND operations.version_available(d.document_id,dv.version_no)
                  AND operations.covers(ts.ticket_id, {actor}, 'View')

                UNION ALL

                -- 3. Spatial Shapefile / FileGDB Import Archives
                SELECT
                    'shapefile_import'::text AS source_type,
                    j.job_id AS document_id,
                    1 AS version_no,
                    NULL::uuid AS feature_id,
                    coalesce(j.requested_layer_name, j.target_layer_id) AS parcel_label,
                    coalesce(j.requested_layer_name, j.original_filename) AS title,
                    j.original_filename,
                    lower(coalesce(substring(j.original_filename FROM '\.[^.]+$'), '.zip')) AS file_extension,
                    'application/zip'::text AS content_type,
                    octet_length(j.source_content)::bigint AS size_bytes, NULL::text AS content_digest,
                    j.created_at AS uploaded_at,
                    (j.status = 'published') AS approved,
                    true AS can_open,
                    NULL::text AS preview_url,
                    NULL::text AS download_url,
                    ('/workspace/imports?job=' || j.job_id::text) AS inspect_url
                FROM imports.jobs j
                WHERE (j.requested_by = {actor} OR EXISTS (
                    SELECT 1 FROM auth.effective_grants g
                    WHERE g.user_id = {actor} AND g.scope_id = j.scope_id AND g.action IN ('View', 'Review', 'ProposeEdit')
                ))

                UNION ALL

                -- 4. Staged Attribute Spreadsheets (Excel / CSV)
                SELECT
                    'sheet_import'::text AS source_type,
                    si.import_id AS document_id,
                    1 AS version_no,
                    NULL::uuid AS feature_id,
                    si.layer_id AS parcel_label,
                    coalesce(si.worksheet, si.filename) AS title,
                    si.filename AS original_filename,
                    lower(coalesce(substring(si.filename FROM '\.[^.]+$'), '.xlsx')) AS file_extension,
                    'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'::text AS content_type,
                    (si.row_count * 256)::bigint AS size_bytes, NULL::text AS content_digest,
                    si.created_at AS uploaded_at,
                    true AS approved,
                    true AS can_open,
                    NULL::text AS preview_url,
                    NULL::text AS download_url,
                    NULL::text AS inspect_url
                FROM records.sheet_imports si
                WHERE si.imported_by = {actor} OR EXISTS (
                    SELECT 1 FROM auth.effective_grants g
                    WHERE g.user_id = {actor} AND g.scope_id = si.scope_id AND g.layer_id = si.layer_id AND g.action = 'View'
                )
                UNION ALL

                SELECT 'message_attachment', v.document_id, v.version_no, NULL::uuid, NULL::text,
                    v.title, v.original_filename, lower(coalesce(substring(v.original_filename FROM '\.[^.]+$'),'')),
                    v.content_type, v.size_bytes::bigint, v.sha256_hex, v.uploaded_at,
                    true, true,
                    '/api/v1/chat/messages/' || v.message_id || '/attachments/' || v.document_id || '?inline=1',
                    '/api/v1/chat/messages/' || v.message_id || '/attachments/' || v.document_id,
                    NULL::text
                FROM chat.message_document_versions v
                WHERE EXISTS (SELECT FROM chat.members m JOIN auth.users u ON u."Id"=m.user_id
                    WHERE m.conversation_id=v.conversation_id AND m.user_id={actor} AND u."IsActive")
            ), accessible AS (
                SELECT DISTINCT ON (document_id, version_no) *
                FROM all_docs
                WHERE ({includeUnapproved} OR approved)
                  AND ({featureFilter}::uuid IS NULL OR feature_id={featureFilter})
                  AND (NOT {useRecentDocuments} OR document_id=ANY({previousDocuments}))
                  AND (NOT ({hasNames} OR {versions}) OR can_open)
                ORDER BY document_id, version_no, can_open DESC, (source_type='feature_document') DESC, source_type
            ), versioned AS (
                SELECT *, count(*) OVER (PARTITION BY document_id)::int AS total_versions,
                    max(version_no) OVER (PARTITION BY document_id) AS latest_version_no
                FROM accessible
            ), scoped AS (
                SELECT *, coalesce(ranking.rank,0) AS filename_rank
                FROM versioned
                LEFT JOIN LATERAL (
                    SELECT max(CASE
                        WHEN names.filename=term OR names.stem=term THEN 3
                        WHEN starts_with(names.filename,term) OR starts_with(names.normalized_title,term) THEN 2
                        WHEN strpos(names.filename,term)>0 OR strpos(names.normalized_title,term)>0 THEN 1 ELSE 0 END) AS rank
                    FROM unnest({filenameTerms}) AS supplied(value)
                    CROSS JOIN LATERAL (SELECT catalog.normalize_ar(supplied.value) AS term) q
                    CROSS JOIN LATERAL (SELECT catalog.normalize_ar(original_filename) AS filename,
                        catalog.normalize_ar(regexp_replace(original_filename,'\.[^.]+$','')) AS stem,
                        catalog.normalize_ar(title) AS normalized_title) names
                    WHERE term <> ''
                ) ranking ON true
            ), named_documents AS (
                SELECT DISTINCT document_id FROM scoped WHERE filename_rank > 0
            )
            SELECT
                source_type AS "SourceType",
                document_id AS "DocumentId",
                version_no AS "VersionNo",
                feature_id AS "FeatureId",
                coalesce(parcel_label, '') AS "ParcelLabel",
                title AS "Title",
                original_filename AS "OriginalFilename",
                file_extension AS "FileExtension",
                content_type AS "ContentType",
                size_bytes AS "SizeBytes", content_digest AS "ContentDigest",
                uploaded_at AS "UploadedAt",
                approved AS "Approved",
                can_open AS "CanOpen",
                CASE WHEN can_open THEN preview_url ELSE NULL END AS "PreviewUrl",
                CASE WHEN can_open THEN download_url ELSE NULL END AS "DownloadUrl",
                CASE WHEN can_open THEN inspect_url ELSE NULL END AS "InspectUrl", count(*) OVER() AS "MatchedCount",
                total_versions AS "TotalVersions", latest_version_no AS "LatestVersionNo"
            FROM scoped
            WHERE (NOT {hasNames} OR filename_rank>0 OR ({versions} AND document_id IN (SELECT document_id FROM named_documents)))
              AND ({normSearch}::text IS NULL OR (
                  catalog.normalize_ar(title) LIKE '%' || catalog.normalize_ar({normSearch}) || '%'
                  OR catalog.normalize_ar(original_filename) LIKE '%' || catalog.normalize_ar({normSearch}) || '%'
                  OR catalog.normalize_ar(parcel_label) LIKE '%' || catalog.normalize_ar({normSearch}) || '%'
                  OR feature_id::text = {normSearch}
              ))
              AND ({fileType}::text IS NULL OR {fileType} = 'all' OR (
                  CASE
                      WHEN {fileType} IN ('cad','dwg','dxf') THEN file_extension IN ('.dwg','.dxf')
                      WHEN {fileType} IN ('pdf') THEN file_extension = '.pdf'
                      WHEN {fileType} IN ('excel','xlsx','csv','sheet') THEN file_extension IN ('.xlsx','.xls','.csv') OR source_type = 'sheet_import'
                      WHEN {fileType} IN ('shapefile','shp','gdb','zip') THEN source_type = 'shapefile_import' OR file_extension IN ('.shp','.zip','.rar','.gdb','.geojson','.gpkg','.kml')
                      WHEN {fileType} IN ('image','png','jpg','jpeg') THEN file_extension IN ('.png','.jpg','.jpeg','.webp','.tif','.tiff')
                      ELSE file_extension LIKE '%' || {fileType} || '%'
                  END
              ))
            ORDER BY CASE WHEN {versions} THEN document_id END,
                CASE WHEN {versions} THEN version_no END DESC, filename_rank DESC, (CASE WHEN {textQuery} <> '' AND can_open THEN EXISTS (
                SELECT FROM docs.document_text_index i WHERE i.document_id=scoped.document_id AND i.version_no=scoped.version_no
                    AND i.tsv @@ websearch_to_tsquery('simple', {textQuery})
            ) ELSE false END) DESC, uploaded_at DESC, version_no DESC, document_id
            LIMIT CASE WHEN {hasNames} OR {versions} THEN NULL WHEN {contentSearch} THEN 251 ELSE 40 END
            """).ToListAsync(token);

        var items = rows.Select(r => new AssistantDocumentItem(
            r.SourceType, r.DocumentId, r.VersionNo, r.FeatureId, r.ParcelLabel.Length == 0 ? null : r.ParcelLabel,
            r.Title, r.OriginalFilename, r.FileExtension, r.ContentType, r.SizeBytes,
            r.UploadedAt, r.Approved, r.CanOpen, r.PreviewUrl, r.DownloadUrl, r.InspectUrl) { ContentDigest = r.ContentDigest }).ToArray();

        var filesList = rows.Select(row => new
        {
            originalFilename = row.OriginalFilename, title = row.Title, parcelLabel = row.ParcelLabel,
            versionNo = row.VersionNo, totalVersions = row.TotalVersions, latestVersionNo = row.LatestVersionNo,
            approved = row.Approved, fileExtension = row.FileExtension, sizeBytes = row.SizeBytes,
            uploadedAt = row.UploadedAt, isLatest = row.VersionNo == row.LatestVersionNo
        }).ToArray();

        if (contentSearch)
        {
            const int maxFiles = 3;
            const int textBudget = 24_000;
            var shown = items.DistinctBy(file => (file.DocumentId, file.VersionNo)).ToArray();
            var selection = shown.Where(file => file.CanOpen
                && file.SourceType is "feature_document" or "planning_cad_source" or "message_attachment")
                .DistinctBy(file => file.DocumentId).Take(maxFiles).ToArray();
            var media = new List<AssistantDocumentMedia>();
            var excerpts = new List<object>();
            var readable = new List<(AssistantDocumentItem File, DocumentEvidence.Passage[] Text)>();
            var ar = new List<string>();
            var en = new List<string>();
            var remaining = textBudget;
            var remainingMediaBytes = 8 * 1024 * 1024;
            var truncated = false;
            for (var i = 0; i < selection.Length; i++)
            {
                var file = selection[i];
                if (file.SizeBytes > DocumentEvidence.MaxFileBytes)
                {
                    ar.Add($"{file.OriginalFilename} أكبر من حد القراءة التلقائية (5 ميبي بايت).");
                    en.Add($"{file.OriginalFilename} exceeds the 5 MiB automatic reading limit.");
                    continue;
                }
                var original = await evidence.ReadFileBytesAsync(actor, file, token);
                if (original is null)
                {
                    ar.Add($"تعذّر تحميل محتوى {file.OriginalFilename} للقراءة.");
                    en.Add($"The content of {file.OriginalFilename} could not be loaded.");
                    continue;
                }
                var id = $"E{i + 1}";
                var attachment = DocumentEvidence.Media(id, original);
                if (attachment is not null && attachment.Bytes.Length > remainingMediaBytes) attachment = null;
                if (attachment is not null)
                {
                    remainingMediaBytes -= attachment.Bytes.Length;
                    media.Add(attachment);
                }
                var pages = await evidence.ReadPagesAsync(file, original, token);
                var budget = remaining / (selection.Length - i);
                var excerpt = new System.Text.StringBuilder();
                foreach (var page in pages)
                {
                    var heading = $"[{page.Label ?? $"Page {page.Number}"}]\n";
                    var available = budget - excerpt.Length - heading.Length - Environment.NewLine.Length;
                    if (available <= 0) { truncated = true; break; }
                    var count = Math.Min(available, page.Text.Length);
                    if (count < page.Text.Length && char.IsHighSurrogate(page.Text[count - 1])) count--;
                    excerpt.Append(heading).Append(page.Text.AsSpan(0, count)).AppendLine();
                    if (count < page.Text.Length) { truncated = true; break; }
                }
                if (excerpt.Length > 0)
                    readable.Add((file, DocumentEvidence.PagePassages(pages, file.FileExtension)));
                if (excerpt.Length > 0 || attachment is not null)
                    excerpts.Add(new { id, file = file.OriginalFilename, parcel = file.ParcelLabel, Text = excerpt.ToString(), visual = attachment is not null });
                else
                {
                    ar.Add($"تعذّرت القراءة التلقائية لمحتوى {file.OriginalFilename}. استخدم رابط الملف لمراجعته.");
                    en.Add($"{file.OriginalFilename} could not be read automatically. Open the file to review it.");
                }
                remaining = Math.Max(0, remaining - excerpt.Length);
            }

            var countMatched = rows.FirstOrDefault()?.MatchedCount ?? 0;
            var additional = Math.Max(0, countMatched - selection.Length);
            if (additional > 0)
            {
                ar.Add($"تم عرض الملفات المطابقة. التحليل يراجع حتى {maxFiles} ملفات، وهناك {additional} نتيجة إضافية.");
                en.Add($"Matching file links are listed below. Analysis covers up to {maxFiles} files, with {additional} additional matches.");
            }
            if (truncated)
            {
                ar.Add("تم اقتطاع النص بعد الوصول إلى حد القراءة. راجع الملف الأصلي لباقي المحتوى.");
                en.Add("Text was truncated at the reading limit. Open the original for the remaining content.");
            }

            var limitationsAr = string.Join("\n\n", ar);
            var limitationsEn = string.Join("\n\n", en);

            // Deterministic offline answers keep exact lookups and counts usable without a provider.
            if (DocumentEvidence.WantsFrequency(question) && readable.FirstOrDefault() is { File: { } frequencyFile, Text: { } frequencyText }
                && DocumentEvidence.WordFrequency(frequencyText) is [var top, ..])
            {
                ar.Insert(0, $"**أكثر كلمة تكرارًا في النص المقروء من {frequencyFile.OriginalFilename}:** «{top.Word}» — **{top.Count}** مرة.");
                en.Insert(0, $"**Most frequent word in the readable text of {frequencyFile.OriginalFilename}:** “{top.Word}” — **{top.Count}** times.");
            }
            else if ((DocumentEvidence.WantsPhone(question) || DocumentEvidence.WantsName(question)) && readable.Count == 1)
            {
                var (file, passages) = readable[0];
                if (DocumentEvidence.WantsName(question) && DocumentEvidence.RequestedName(passages) is { } name)
                {
                    ar.Insert(0, $"**الاسم:** {name.Text} ({file.OriginalFilename})");
                    en.Insert(0, $"**Name:** {name.Text} ({file.OriginalFilename})");
                }
                if (DocumentEvidence.WantsPhone(question) && DocumentEvidence.RequestedPhone(passages) is { } phone)
                {
                    ar.Insert(0, $"**رقم الهاتف:** {DocumentEvidence.PhoneValue(phone)} ({file.OriginalFilename})");
                    en.Insert(0, $"**Phone:** {DocumentEvidence.PhoneValue(phone)} ({file.OriginalFilename})");
                }
            }
            else if (readable.Count > 0)
            {
                foreach (var (file, passages) in readable)
                {
                    var sample = string.Join("\n", DocumentEvidence.Rank(passages, question).Concat(passages)
                        .DistinctBy(passage => passage.Text).Take(4).Select(passage => passage.Text));
                    if (sample.Length > 900) sample = sample[..900] + "…";
                    ar.Insert(0, $"**مقتطف من {file.OriginalFilename}**\n{sample}");
                    en.Insert(0, $"**Excerpt from {file.OriginalFilename}**\n{sample}");
                }
            }
            if (media.Count > 0 && readable.Count == 0)
            {
                ar.Insert(0, "الملفات متاحة للمعاينة. تعذّر على المساعد تأكيد محتواها بصريًا، ولم يتوفر نص بديل يمكن التحقق منه.");
                en.Insert(0, "The files are available to preview. The assistant could not verify the visual contents and no text fallback was available.");
            }
            else if (ar.Count == 0)
            {
                ar.Add("لم يتوفر نص قابل للقراءة للطلب ضمن الملفات المتاحة لك.");
                en.Add("No readable text for the request was available within your permissions.");
            }

            return new ToolExecutionResult
            {
                Status = excerpts.Count > 0 ? "Answered" : "NoEvidence", ToolName = Name, Mode = "document_content",
                AnswerAr = string.Join("\n\n", ar), AnswerEn = string.Join("\n\n", en),
                DocumentNotesAr = limitationsAr, DocumentNotesEn = limitationsEn,
                SummaryFacts = new { files = countMatched, analyzedFiles = excerpts.Count, additionalMatches = additional, truncated, excerpts, filesList },
                Documents = shown,
                AllowDocumentNarration = excerpts.Count > 0,
                DocumentMedia = media.ToArray(),
                HighlightFeatureIds = shown.Where(file => file.FeatureId.HasValue).Select(file => file.FeatureId!.Value).Distinct().ToArray(),
                ContextParcelLabel = parcelId
            };
        }

        var approvedCnt = items.Count(i => i.Approved);
        var unapprovedCnt = items.Length - approvedCnt;
        var featureIds = items.Where(i => i.FeatureId is Guid).Select(i => i.FeatureId!.Value).Distinct().ToArray();

        var sources = items.Where(i => i.FeatureId is Guid)
            .DistinctBy(i => i.FeatureId)
            .Take(6)
            .Select(i => new AssistantSource(i.FeatureId!.Value, i.VersionNo, i.ParcelLabel ?? i.Title, null, 0, i.SourceType, $"/api/v1/features/{i.FeatureId}"))
            .ToArray();

        var answerEn = items.Length == 0
            ? $"No matching documents found across feature files, CAD sources, Shapefiles, or spreadsheets for \"{filenameQuery ?? normSearch ?? fileType ?? "query"}\"."
            : $"Found **{items.Length}** file(s) across the 4 official ACUD archive sources (**{approvedCnt}** approved, **{unapprovedCnt}** unapproved/draft).";
        var answerAr = items.Length == 0
            ? $"لم يتم العثور على مستندات أو ملفات مطابقة عبر الأرشيف الموحد لـ \"{filenameQuery ?? normSearch ?? fileType ?? "البحث"}\"."
            : $"تم العثور على **{items.Length}** ملفاً في مصادر الأرشيف الأربعة (**{approvedCnt}** معتمدة، و**{unapprovedCnt}** مسودة/قيد المراجعة).";

        if ((hasNames || versions) && filesList.Length > 0)
        {
            answerAr += "\n\n" + string.Join("\n", filesList.Select(file =>
                $"• {file.originalFilename} — {file.parcelLabel} · إصدار {file.versionNo}، الأحدث {file.latestVersionNo} ({file.totalVersions} إصدار)."));
            answerEn += "\n\n" + string.Join("\n", filesList.Select(file =>
                $"• {file.originalFilename} — {file.parcelLabel} · version {file.versionNo}, latest {file.latestVersionNo} ({file.totalVersions} version(s))."));
        }

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "documents",
            SummaryFacts = new { total = items.Length, approvedCnt, unapprovedCnt, query = normSearch, filesList },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis =
            [
                new("total_docs", "Matching Files", "الملفات المطابقة", items.Length.ToString(), "Across 4 archive stores", "عبر 4 مصادر حقيقية", "red"),
                new("approved_docs", "Approved Files", "النسخ المعتمدة", approvedCnt.ToString(), $"{unapprovedCnt} draft / unapproved", $"{unapprovedCnt} مسودة / غير معتمدة", "ink")
            ],
            Documents = items,
            Sources = sources,
            HighlightFeatureIds = featureIds,
            HighlightReasonEn = featureIds.Length > 0 ? "Highlighted parcels matching retrieved documents" : null,
            HighlightReasonAr = featureIds.Length > 0 ? "تظليل القطع المرتبطة بالملفات المستخرجة" : null,
            Followups = items.Length > 0 && items[0].ParcelLabel is { } lbl && lbl != "Master Plan"
                ? [new("Open Parcel Layout", "توليد لوحة للقطعة", $"Generate layout for {lbl}", "generate_parcel_layout")]
                : [new("Audit Data Quality", "تدقيق نواقص المستندات", "Run data quality audit on transacted parcels", "run_data_quality_audit")],
            ContextParcelLabel = !string.IsNullOrWhiteSpace(parcelId) ? parcelId : context.ActiveParcelLabel
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static bool? GetBool(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;

    private sealed record ParcelCandidate(Guid Id, string Label);

    private sealed record UnifiedDocRow(
        string SourceType,
        Guid DocumentId,
        int VersionNo,
        Guid? FeatureId,
        string ParcelLabel,
        string Title,
        string OriginalFilename,
        string FileExtension,
        string ContentType,
        long SizeBytes,
        string? ContentDigest,
        DateTimeOffset UploadedAt,
        bool Approved,
        bool CanOpen,
        string? PreviewUrl,
        string? DownloadUrl,
        string? InspectUrl,
        long MatchedCount, int TotalVersions, int LatestVersionNo);
}
