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

    internal static string? FilenameQuery(string question)
    {
        var quoted = Regex.Match(question, """(?:["«“])([^"»”]{3,200})(?:["»”])""");
        if (quoted.Success && Regex.IsMatch(question, @"(?:file|document|ملف|فايل|مستند)|\.[a-z]{2,7}\b", RegexOptions.IgnoreCase))
            return quoted.Groups[1].Value.Trim();
        var named = Regex.Match(question, @"(?:اسم\s+(?:ال)?(?:ملف|فايل|مستند)|(?:ملف|فايل|مستند)\s+(?:اسمه|بعنوان)|(?:file(?:name)?|document)\s+(?:called|named|titled)|filename)\s*[:=]?\s*(?<name>[^؟?،,;\n]+)",
            RegexOptions.IgnoreCase);
        if (named.Success)
        {
            var phrase = Regex.Split(named.Groups["name"].Value,
                @"\s+(?:وقولي|وقل|واستخرج|واطلع|واقرأ|وجيب|وعايز|ومحتاج|and\s+(?:tell|extract|read|show|give)|what\s+is)\s+", RegexOptions.IgnoreCase)[0];
            if (phrase.Trim().Length >= 3) return phrase.Trim().TrimEnd('.');
        }
        var withExtension = Regex.Match(question,
            @"(?<name>[\p{L}\p{N}_-][\p{L}\p{N}\p{M}_.-]*\.(?:pdf|docx?|xlsx?|pptx?|csv|txt|geojson|json|dwg|dxf|shp|zip|kml|gdb|gpkg|png|jpe?g))\b",
            RegexOptions.IgnoreCase);
        return withExtension.Success ? withExtension.Groups["name"].Value : null;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var rawQuery = (GetString(args, "query") ?? string.Empty).Trim();
        var parcelId = GetString(args, "parcel_id");
        var fileType = GetString(args, "file_type")?.Trim().ToLowerInvariant();
        var includeUnapproved = GetBool(args, "include_unapproved") ?? true;

        var question = context.RawQuestion ?? rawQuery;
        var normalized = Orchestration.FastPathDetector.NormalizeDigits(question);
        var filenameQuery = FilenameQuery(question);
        if (filenameQuery is not null) fileType = null;
        var namedFact = filenameQuery is not null && Regex.IsMatch(question,
            @"(?:\b(?:what|when|who|why|how\s+(?:many|much)|read|summari[sz]e|extract|analy[sz]e)\b|(?:إيه|ايه|كام|امتى|استخرج|اقرأ|اقرا|لخص|حلل|ماذا|اذكر|هل))",
            RegexOptions.IgnoreCase);
        var contentSearch = GetBool(args, "read_content") == true || DocumentEvidence.IsContentQuestion(question) || namedFact;
        var shortCode = Regex.Match(normalized, @"(?:قطعة|القطعة|parcel)\s*(?:(?:اللي\s+فيها\s+)?(?:رقم|no\.?|number|#)\s*)?(\d{1,5})(?![\d-])", RegexOptions.IgnoreCase);
        if (shortCode.Success) parcelId = shortCode.Groups[1].Value;
        var followup = DocumentEvidence.IsReferenceToPrevious(question) ||
            (DocumentEvidence.IsDocumentFollowup(question) && !Regex.IsMatch(question, @"فايلين|ملفين|\btwo\b|\bnew\b|جديد", RegexOptions.IgnoreCase));
        var previousDocuments = followup && !shortCode.Success && filenameQuery is null && !DocumentEvidence.NamesAFile(question)
            && string.IsNullOrWhiteSpace(parcelId) ? context.LastDocumentIds : [];
        if (previousDocuments.Length == 0 && followup && filenameQuery is null && !DocumentEvidence.NamesAFile(question) && string.IsNullOrWhiteSpace(parcelId))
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
        var normSearch = filenameQuery is not null || contentSearch || featureFilter.HasValue || previousDocuments.Length > 0 || rawQuery.Length == 0 ? null : rawQuery;
        var textQuery = contentSearch ? DocumentEvidence.IndexTerms(question) : "";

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
            ), scoped AS (
                SELECT *,
                    CASE WHEN {filenameQuery}::text IS NULL THEN 0
                        WHEN strpos(catalog.normalize_ar({question}),catalog.normalize_ar(original_filename))>0
                            OR catalog.normalize_ar(original_filename)=catalog.normalize_ar({filenameQuery}) THEN 2
                        WHEN strpos(catalog.normalize_ar(original_filename),catalog.normalize_ar({filenameQuery}))>0 THEN 1
                        ELSE 0 END AS filename_rank
                FROM all_docs
                WHERE ({includeUnapproved} OR approved)
                  AND ({featureFilter}::uuid IS NULL OR feature_id={featureFilter})
                  AND (cardinality({previousDocuments})=0 OR document_id=ANY({previousDocuments}))
                  AND ({filenameQuery}::text IS NULL OR can_open)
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
                CASE WHEN can_open THEN inspect_url ELSE NULL END AS "InspectUrl"
            FROM scoped
            WHERE ({filenameQuery}::text IS NULL OR (filename_rank>0 AND filename_rank=(SELECT max(filename_rank) FROM scoped)))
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
            ORDER BY (CASE WHEN {textQuery} <> '' AND can_open THEN EXISTS (
                SELECT FROM docs.document_text_index i WHERE i.document_id=scoped.document_id AND i.version_no=scoped.version_no
                    AND i.tsv @@ websearch_to_tsquery('simple', {textQuery})
            ) ELSE false END) DESC, approved DESC, uploaded_at DESC
            LIMIT CASE WHEN {contentSearch} THEN 251 ELSE 40 END
            """).ToListAsync(token);

        var items = rows.Select(r => new AssistantDocumentItem(
            r.SourceType, r.DocumentId, r.VersionNo, r.FeatureId, r.ParcelLabel.Length == 0 ? null : r.ParcelLabel,
            r.Title, r.OriginalFilename, r.FileExtension, r.ContentType, r.SizeBytes,
            r.UploadedAt, r.Approved, r.CanOpen, r.PreviewUrl, r.DownloadUrl, r.InspectUrl) { ContentDigest = r.ContentDigest }).ToArray();

        if (contentSearch)
        {
            var readable = new List<(AssistantDocumentItem File, DocumentEvidence.Passage[] Text, int Score)>();
            var incomplete = items.Length > 250;
            foreach (var file in items.Where(item => item.CanOpen && item.SourceType is "feature_document" or "planning_cad_source" or "message_attachment")
                .DistinctBy(item => (item.DocumentId, item.VersionNo)).Take(250))
            {
                try
                {
                    var passages = await evidence.ReadAsync(actor, file, token);
                    if (passages.Length > 0) readable.Add((file, passages, DocumentEvidence.MatchScore(file, passages, question)));
                    else incomplete = true;
                }
                catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or JsonException or IOException or InvalidDataException or OperationCanceledException)
                {
                    incomplete = true;
                }
            }

            var sorted = readable.Where(item => item.Score > 0 || filenameQuery is not null || featureFilter.HasValue || previousDocuments.Length > 0)
                .OrderByDescending(item => item.Score).ThenByDescending(item => item.File.VersionNo).ToArray();
            var ar = new List<string>();
            var en = new List<string>();
            var cited = new List<AssistantDocumentItem>();
            var analysis = (DocumentEvidence.WantsAnalysis(question) || namedFact) && !DocumentEvidence.WantsPhone(question)
                && !DocumentEvidence.WantsName(question) && !DocumentEvidence.WantsFrequency(question);
            var excerpts = new List<object>();
            void Add(AssistantDocumentItem file, string arabic, string english)
            {
                ar.Add(arabic); en.Add(english); cited.Add(file);
            }

            if (DocumentEvidence.WantsPhone(question) || DocumentEvidence.WantsName(question))
            {
                var candidates = sorted
                    .Where(item => !DocumentEvidence.Cv().IsMatch(question) || DocumentEvidence.Cv().IsMatch(item.File.OriginalFilename + " " + string.Join(' ', item.Text.Select(line => line.Text))))
                    .Where(item => !Regex.IsMatch(question, @"GIS\s+Engineer", RegexOptions.IgnoreCase)
                        || item.Text.Any(line => Regex.IsMatch(line.Text, @"GIS\s+Engineer", RegexOptions.IgnoreCase)))
                    .Where(item => !DocumentEvidence.WantsPhone(question) || DocumentEvidence.RequestedPhone(item.Text) is not null)
                    .Where(item => !DocumentEvidence.WantsName(question) || DocumentEvidence.RequestedName(item.Text) is not null)
                    .DistinctBy(item => item.File.DocumentId).Take(4).ToArray();
                var named = candidates.Where(entry => question.Contains(entry.File.OriginalFilename, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (named.Length > 0) candidates = named;
                if (candidates.Length > 1)
                {
                    ar.Add("أكتر من ملف يطابق وصف الشخص. حدّد اسم الملف أو الكود الكامل للقطعة علشان أجيب بيانات الشخص الصحيح.");
                    en.Add("More than one file matches the person described. Specify the filename or full parcel code to identify the right person.");
                    cited.AddRange(candidates.Select(entry => entry.File));
                    candidates = [];
                }
                foreach (var entry in candidates)
                {
                    if (DocumentEvidence.WantsName(question) && DocumentEvidence.RequestedName(entry.Text) is { } name)
                    {
                        var value = name.Text.Split(':', '：').Last().Trim();
                        Add(entry.File, $"**الاسم:** {value} ({entry.File.OriginalFilename} · {name.Location})",
                            $"**Name:** {value} ({entry.File.OriginalFilename} · {name.Location})");
                    }
                    if (DocumentEvidence.WantsPhone(question) && DocumentEvidence.RequestedPhone(entry.Text) is { } phone)
                    {
                        var value = DocumentEvidence.PhoneValue(phone);
                        Add(entry.File, $"**رقم الهاتف:** \u2066{value}\u2069 ({entry.File.OriginalFilename} · {phone.Location})",
                            $"**Phone:** {value} ({entry.File.OriginalFilename} · {phone.Location})");
                    }
                }
            }

            if (DocumentEvidence.WantsFrequency(question))
            {
                var frequencyFiles = sorted.Where(item => !cited.Any(file => file.DocumentId == item.File.DocumentId)
                    || !Regex.IsMatch(question, @"(?:التاني|الثاني|الآخر|other|second)", RegexOptions.IgnoreCase))
                    .DistinctBy(item => item.File.DocumentId).Take(1);
                foreach (var entry in frequencyFiles)
                {
                    var frequency = DocumentEvidence.WordFrequency(entry.Text);
                    if (frequency is [var top, ..])
                        Add(entry.File, $"**أكثر كلمة تكرارًا في النص المقروء من {entry.File.OriginalFilename}:** «{top.Word}» — **{top.Count}** مرة.",
                            $"**Most frequent word in the readable text of {entry.File.OriginalFilename}:** “{top.Word}” — **{top.Count}** times.");
                }
            }

            if (!DocumentEvidence.WantsPhone(question) && !DocumentEvidence.WantsName(question) && !DocumentEvidence.WantsFrequency(question))
            {
                var summaryRequested = filenameQuery is not null && Regex.IsMatch(question,
                    @"(?:summari[sz]e|summary|لخ[ّ]?ص|ملخص)", RegexOptions.IgnoreCase);
                foreach (var entry in sorted.Take(5))
                {
                    var contentQuestion = question.Replace(entry.File.OriginalFilename, " ", StringComparison.OrdinalIgnoreCase);
                    if (filenameQuery is not null)
                        contentQuestion = contentQuestion.Replace(filenameQuery, " ", StringComparison.OrdinalIgnoreCase);
                    var ranked = DocumentEvidence.Rank(entry.Text, contentQuestion);
                    var passages = summaryRequested
                        ? ranked.Concat(entry.Text.Where(passage => passage.Text.Length <= 650)).DistinctBy(passage => passage.Text).Take(8)
                        : ranked.Take(analysis ? 2 : 1);
                    foreach (var passage in passages)
                    {
                        if (entry.File.SourceType != "message_attachment")
                            excerpts.Add(new { id = $"E{excerpts.Count + 1}", file = entry.File.OriginalFilename, parcel = entry.File.ParcelLabel, passage.Location, passage.Text });
                        Add(entry.File, $"**{entry.File.OriginalFilename} · {passage.Location}**\n{passage.Text}",
                            $"**{entry.File.OriginalFilename} · {passage.Location}**\n{passage.Text}");
                    }
                }
            }

            var shown = (filenameQuery is null ? cited.AsEnumerable() : items)
                .DistinctBy(file => (file.DocumentId, file.VersionNo)).ToArray();
            if (ar.Count == 0)
            {
                ar.Add("لم أجد المعلومة المطلوبة بشكل يمكن تأكيده من النص المقروء للملفات المتاحة لك.");
                en.Add("I couldn't verify the requested information in the readable text of the files available to you.");
            }
            if (incomplete)
            {
                ar.Add("بعض الملفات لها محتوى غير قابل للقراءة أو تتجاوز حدود المعالجة.");
                en.Add("Some files have unreadable content or exceed the processing limits.");
            }
            return new ToolExecutionResult
            {
                Status = cited.Count > 0 ? "Answered" : "NoEvidence", ToolName = Name, Mode = "document_content",
                AnswerAr = string.Join("\n\n", ar), AnswerEn = string.Join("\n\n", en),
                SummaryFacts = new { files = shown.Length, excerpts }, Documents = shown,
                AllowDocumentNarration = analysis && excerpts.Count > 0 && shown.All(file => file.SourceType != "message_attachment"),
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

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "documents",
            SummaryFacts = new { total = items.Length, approvedCnt, unapprovedCnt, query = normSearch },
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
        string? InspectUrl);
}
