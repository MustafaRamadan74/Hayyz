using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #7: Retrieves complete audit history, PostGIS geometry diffs
/// (area before/after, % delta, centroid displacement in metres in EPSG:22992), and gated drafts.
/// </summary>
public sealed class GetParcelHistoryTool(ACUDDbContext db) : IAssistantTool
{
    public string Name => "get_parcel_history";
    public string Description => "Fetch complete parcel geometry change history & PostGIS diffs with draft access gating.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var rawParcel = GetString(args, "parcel_id")?.Trim();
        if (string.IsNullOrWhiteSpace(rawParcel))
            rawParcel = context.ActiveParcelLabel ?? context.ActiveFeatureIds.FirstOrDefault().ToString("D");

        var includeDrafts = GetBool(args, "include_drafts") ?? false;
        var isGuid = Guid.TryParse(rawParcel, out var parsedFid);

        var target = await db.Database.SqlQuery<TargetParcelInfo>($"""
            SELECT p.feature_id AS "FeatureId",
                   p.parcel_number AS "ParcelNumber",
                   p.district_name AS "District",
                   p.area_sqm AS "AreaSqM",
                   r.version AS "Version"
            FROM gis.parcel_health_scores({actor}) p
            JOIN gis.feature_registry r USING (feature_id)
            WHERE NOT r.archived
              AND docs.feature_has_grant(p.feature_id, {actor}, 'View')
              AND (
                  ({isGuid} AND p.feature_id = {parsedFid})
                  OR catalog.normalize_ar(p.parcel_number) = catalog.normalize_ar({rawParcel})
                  OR catalog.normalize_ar(p.parcel_number) LIKE '%' || catalog.normalize_ar({rawParcel}) || '%'
              )
            ORDER BY CASE WHEN catalog.normalize_ar(p.parcel_number) = catalog.normalize_ar({rawParcel}) THEN 0 ELSE 1 END,
                     length(p.parcel_number)
            LIMIT 1
            """).SingleOrDefaultAsync(token);

        if (target is null)
        {
            return new ToolExecutionResult
            {
                Status = "NotRegistered",
                ToolName = Name,
                Mode = "history",
                SummaryFacts = new { parcelId = rawParcel, found = false },
                AnswerEn = $"Not registered in ACUD database: parcel \"{rawParcel}\" was not found in your authorized scope.",
                AnswerAr = $"غير مسجل في قاعدة بيانات ACUD: القطعة \"{rawParcel}\" غير موجودة ضمن نطاق صلاحياتك."
            };
        }

        // Strict permission check before exposing unapproved drafts
        var canSeeDrafts = includeDrafts && await db.Database.SqlQuery<bool>($"""
            SELECT docs.feature_has_grant({target.FeatureId}, {actor}, 'ProposeEdit')
                OR docs.feature_has_grant({target.FeatureId}, {actor}, 'Review') AS "Value"
            """).SingleAsync(token);

        var entries = await db.Database.SqlQuery<HistoryRow>($"""
            WITH all_hist AS (
                -- Spatial change items + Base Version Geometry Diff in EPSG:22992
                SELECT
                    r.request_id,
                    i.operation,
                    r.status,
                    pu."UserName" AS actor_name,
                    rv."UserName" AS reviewer_name,
                    coalesce(r.decided_at, r.submitted_at, r.created_at) AS occurred_at,
                    r.decision_reason AS notes,
                    (r.status IN ('draft', 'submitted')) AS is_draft,
                    public.ST_Area(bv.shape_snapshot)::double precision AS area_before,
                    public.ST_Area(i.proposed_shape)::double precision AS area_after,
                    coalesce(public.ST_Distance(public.ST_Centroid(bv.shape_snapshot), public.ST_Centroid(i.proposed_shape)), 0)::double precision AS centroid_shift_m
                FROM review.change_items i
                JOIN review.change_requests r USING (request_id)
                LEFT JOIN review.base_versions bv USING (item_id)
                LEFT JOIN auth.users pu ON pu."Id" = r.proposer_id
                LEFT JOIN auth.users rv ON rv."Id" = r.reviewer_id
                WHERE i.feature_id = {target.FeatureId}
                  AND (r.status = 'approved' OR ({canSeeDrafts} AND review.request_access(r.request_id, {actor})))

                UNION ALL

                -- Lineage parent/child splits & merges
                SELECT
                    l.request_id,
                    'lineage_split_merge'::text AS operation,
                    r.status,
                    pu."UserName" AS actor_name,
                    rv."UserName" AS reviewer_name,
                    coalesce(r.decided_at, r.created_at) AS occurred_at,
                    CASE WHEN l.parent_feature_id = {target.FeatureId}
                         THEN 'Split/Merged into child feature ' || l.child_feature_id::text
                         ELSE 'Created from parent feature ' || l.parent_feature_id::text END AS notes,
                    false AS is_draft,
                    NULL::double precision AS area_before,
                    NULL::double precision AS area_after,
                    0::double precision AS centroid_shift_m
                FROM review.feature_lineage l
                JOIN review.change_requests r USING (request_id)
                LEFT JOIN auth.users pu ON pu."Id" = r.proposer_id
                LEFT JOIN auth.users rv ON rv."Id" = r.reviewer_id
                WHERE (l.parent_feature_id = {target.FeatureId} OR l.child_feature_id = {target.FeatureId})
                  AND r.status = 'approved'
            )
            SELECT
                request_id AS "RequestId",
                operation AS "Operation",
                status AS "Status",
                actor_name AS "ActorName",
                reviewer_name AS "ReviewerName",
                occurred_at AS "OccurredAt",
                notes AS "Notes",
                is_draft AS "IsDraft",
                area_before AS "AreaBefore",
                area_after AS "AreaAfter",
                centroid_shift_m AS "CentroidShift"
            FROM all_hist
            ORDER BY occurred_at DESC
            LIMIT 30
            """).ToListAsync(token);

        var history = entries.Select(e =>
        {
            AssistantGeometryDiff? diff = null;
            if (e.AreaBefore is double before && before > 0 && e.AreaAfter is double after)
            {
                var deltaPct = Math.Round((after - before) * 100.0 / before, 2);
                diff = new AssistantGeometryDiff(Math.Round(before, 2), Math.Round(after, 2), deltaPct, Math.Round(e.CentroidShift ?? 0, 2));
            }
            return new AssistantHistoryEntry(e.RequestId, e.Operation, e.Status, e.ActorName, e.ReviewerName, e.OccurredAt, e.Notes, e.IsDraft, diff);
        }).ToArray();

        var draftCount = history.Count(h => h.IsDraft);
        var approvedCount = history.Length - draftCount;
        var answerEn = history.Length == 0
            ? $"Parcel **{target.ParcelNumber}** (v{target.Version}) has no recorded post-baseline spatial change requests."
            : $"Retrieved **{history.Length}** history entries for parcel **{target.ParcelNumber}** (current v{target.Version}): **{approvedCount}** approved and **{draftCount}** gated draft/pending item(s) with PostGIS geometry diffs.";
        var answerAr = history.Length == 0
            ? $"القطعة **{target.ParcelNumber}** (الإصدار المعتمد v{target.Version}) لا توجد عليها طلبات تعديل هندسي مسجلة بعد الأساس."
            : $"تم استرجاع **{history.Length}** سجلاً تاريخياً للقطعة **{target.ParcelNumber}** (v{target.Version}): منها **{approvedCount}** سجل معتمد و**{draftCount}** مسودة/قيد المراجعة مع حساب الفروق الهندسية في PostGIS.";

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "history",
            SummaryFacts = new { target.FeatureId, target.ParcelNumber, target.Version, totalEntries = history.Length, approvedCount, draftCount },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis =
            [
                new("hist_ver", "Current Version", "الإصدار المعتمد", $"v{target.Version}", target.ParcelNumber, target.ParcelNumber, "red"),
                new("hist_entries", "Audit Events", "سجلات التعديل", history.Length.ToString(), $"{approvedCount} approved · {draftCount} draft", $"{approvedCount} معتمد · {draftCount} مسودة", "ink")
            ],
            Sources = [new AssistantSource(target.FeatureId, target.Version, target.ParcelNumber, target.District, target.AreaSqM, "parcel", $"/api/v1/features/{target.FeatureId}")],
            History = history,
            HighlightFeatureIds = [target.FeatureId],
            HighlightReasonEn = $"Audit history & geometry diff for {target.ParcelNumber}",
            HighlightReasonAr = $"السجل الهندسي للقطعة {target.ParcelNumber}",
            Followups =
            [
                new("Inspect Documents", "عرض ملفات القطعة", $"Show documents for {target.ParcelNumber}", "search_documents"),
                new("Generate Vector Layout", "توليد اللوحة المساحية", $"Generate layout for {target.ParcelNumber}", "generate_parcel_layout")
            ],
            ContextFeatureIds = [target.FeatureId],
            ContextParcelLabel = target.ParcelNumber,
            ContextDistrict = target.District
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static bool? GetBool(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;

    private sealed record TargetParcelInfo(Guid FeatureId, string ParcelNumber, string District, double AreaSqM, long Version);
    private sealed record HistoryRow(
        Guid RequestId,
        string Operation,
        string Status,
        string? ActorName,
        string? ReviewerName,
        DateTimeOffset OccurredAt,
        string? Notes,
        bool IsDraft,
        double? AreaBefore,
        double? AreaAfter,
        double? CentroidShift);
}
