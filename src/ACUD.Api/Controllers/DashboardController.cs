using System.Text.Json;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Api.Controllers;

/// <summary>Summary metrics and scoped parcel map features for the executive dashboard.</summary>
public sealed record DashboardSummary(
    int TotalParcels,
    double TotalAreaSqM,
    double TotalAreaFeddan,
    int PendingReviewCount,
    int PendingRemovalCount,
    int LicensedCount,
    double LicensedPercent,
    DashboardCategory[] Categories,
    DashboardDistrict[] ByDistrict,
    DashboardLandUse[] ByLandUse,
    DashboardLicenseStatus[] ByLicenseStatus,
    DashboardDeveloper[] TopDevelopers,
    string[] AllDistricts,
    DashboardLandUseOption[] AllLandUses,
    DashboardParcel[] Parcels);

/// <summary>Aggregated count, area, and percentage for one land category.</summary>
public sealed record DashboardCategory(string Key, int Count, double AreaSqM, double Percent);

/// <summary>Per-district land category breakdown.</summary>
public sealed record DashboardDistrict(
    string District,
    int Transacted,
    int Untransacted,
    int Utility,
    int Total,
    double AreaSqM);

/// <summary>Aggregated count and area by primary land use.</summary>
public sealed record DashboardLandUse(int Code, string Label, int Count, double AreaSqM);

/// <summary>Aggregated count by licensing status.</summary>
public sealed record DashboardLicenseStatus(int Status, string LabelEn, string LabelAr, int Count);

/// <summary>Aggregated count and area for top developers.</summary>
public sealed record DashboardDeveloper(string Developer, int Count, double AreaSqM);

/// <summary>Filter option for land use codes.</summary>
public sealed record DashboardLandUseOption(int Code, string Label);

/// <summary>Parcel summary and geometry rendered on the executive dashboard map.</summary>
public sealed record DashboardParcel(
    Guid FeatureId,
    string LayerId,
    string Label,
    string? District,
    string? Project,
    string? Developer,
    int? StatusId,
    int LicenseStatus,
    string Category,
    double AreaSqM,
    string? UseLabel,
    JsonElement? Geometry);

[ApiController]
[Route("api/v1/dashboard")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DashboardController(ACUDDbContext database, ILogger<DashboardController> logger) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("summary")]
    [ProducesResponseType<DashboardSummary>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DashboardSummary>> Summary(
        [FromQuery] string? category = null,
        [FromQuery] Guid? scopeId = null,
        [FromQuery] string? district = null,
        [FromQuery] int? landUse = null,
        CancellationToken token = default)
    {
        var filterCategory = category is "transacted" or "untransacted" or "utility" ? category : null;
        var filterDistrict = string.IsNullOrWhiteSpace(district) ? null : district.Trim();
        try
        {
            var json = await database.Database.SqlQuery<string>($"""
                SELECT gis.dashboard_summary({Actor}, {filterCategory}, {scopeId}, {filterDistrict}, {landUse}) AS "Value"
                """).SingleAsync(token);

            return JsonSerializer.Deserialize<DashboardSummary>(json)!;
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.InsufficientPrivilege)
        {
            logger.LogWarning(ex, "Dashboard DB function unavailable; serving direct read-only SQL fallback.");
            return await BuildReadOnlySummaryAsync(filterCategory, scopeId, filterDistrict, landUse, token);
        }
    }

    private async Task<DashboardSummary> BuildReadOnlySummaryAsync(
        string? filterCategory,
        Guid? scopeId,
        string? filterDistrict,
        int? landUse,
        CancellationToken token)
    {
        var json = await database.Database.SqlQuery<string>($"""
            WITH allowed_scopes AS MATERIALIZED (
                SELECT DISTINCT g.scope_id
                FROM auth.effective_grants g
                WHERE g.user_id = {Actor} AND g.layer_id = 'cp_parcel' AND g.action = 'View'
                  AND ({scopeId}::uuid IS NULL OR g.scope_id = {scopeId})
            ),
            base_parcels AS MATERIALIZED (
                SELECT DISTINCT ON (f.feature_id)
                    f.feature_id,
                    f.layer_id,
                    coalesce(nullif(btrim(f.label), ''), f."OBJECTID"::text) AS label,
                    coalesce(nullif(btrim(f.district), ''), 'غير محدد') AS district,
                    f.project,
                    nullif(btrim(f.attributes->>'developer_name'), '') AS developer,
                    CASE WHEN coalesce(f.attributes->>'landuse_type_id', '') ~ '^\d+$'
                         THEN (f.attributes->>'landuse_type_id')::int END AS landuse_type_id,
                    pu.label AS use_label,
                    CASE WHEN coalesce(f.attributes->>'status_id', '') ~ '^\d+$'
                         THEN (f.attributes->>'status_id')::int END AS status_id,
                    CASE WHEN coalesce(f.attributes->>'license_status', '') ~ '^\d+$'
                         THEN (f.attributes->>'license_status')::int ELSE 0 END AS license_status,
                    round(coalesce(
                        CASE WHEN coalesce(f.attributes->>'total_area', '') ~ '^\d+(\.\d+)?$'
                             THEN nullif((f.attributes->>'total_area')::numeric, 0) END,
                        public.ST_Area(f.shape)::numeric
                    ), 2)::double precision AS area_sqm,
                    f.shape,
                    CASE
                        WHEN (CASE WHEN coalesce(f.attributes->>'landuse_type_id', '') ~ '^\d+$' THEN (f.attributes->>'landuse_type_id')::int END)
                             IN (4,5,6,7,8,9,10,11,12,13,16,18,19,20,21,22,23,29)
                          OR (CASE WHEN coalesce(f.attributes->>'specific_landuse_id', '') ~ '^\d+$' THEN (f.attributes->>'specific_landuse_id')::int END)
                             IN (1216,1217,1218,40001,40002)
                        THEN 'utility'
                        WHEN (CASE WHEN coalesce(f.attributes->>'status_id', '') ~ '^\d+$' THEN (f.attributes->>'status_id')::int END) = 4
                          OR (CASE WHEN coalesce(f.attributes->>'landuse_type_id', '') ~ '^\d+$' THEN (f.attributes->>'landuse_type_id')::int END) = 41
                          OR (
                              nullif(btrim(f.attributes->>'status_id'), '') IS NULL
                              AND nullif(btrim(f.attributes->>'allocationd_date'), '') IS NULL
                              AND nullif(btrim(f.attributes->>'developer_name'), '') IS NULL
                          )
                        THEN 'untransacted'
                        ELSE 'transacted'
                    END AS category
                FROM catalog.feature_read f
                JOIN gis.feature_registry r USING (feature_id)
                JOIN auth.feature_scopes fs USING (feature_id)
                JOIN allowed_scopes a ON a.scope_id = fs.scope_id
                LEFT JOIN ref.primary_use pu ON pu.code = (
                    CASE WHEN coalesce(f.attributes->>'landuse_type_id', '') ~ '^\d+$'
                         THEN (f.attributes->>'landuse_type_id')::int END
                )
                WHERE f.layer_id = 'cp_parcel' AND NOT r.archived
                ORDER BY f.feature_id
            ),
            filtered_parcels AS MATERIALIZED (
                SELECT * FROM base_parcels
                WHERE ({filterCategory}::text IS NULL OR category = {filterCategory})
                  AND ({filterDistrict}::text IS NULL OR district = {filterDistrict})
                  AND ({landUse}::int IS NULL OR coalesce(landuse_type_id, 999) = {landUse})
            ),
            totals AS (
                SELECT count(*)::int AS total_count,
                       coalesce(sum(area_sqm), 0)::double precision AS total_area,
                       round((coalesce(sum(area_sqm), 0) / 4200.83)::numeric, 2)::double precision AS total_feddan,
                       count(*) FILTER (WHERE license_status IN (1, 3))::int AS licensed_count
                FROM filtered_parcels
            ),
            pending_reviews AS (
                SELECT count(*)::int AS cnt
                FROM review.change_requests r
                WHERE r.status = 'submitted'
                  AND r.scope_id IN (SELECT scope_id FROM allowed_scopes)
            ),
            pending_removals AS (
                SELECT count(*)::int AS cnt
                FROM operations.removals rem
                JOIN review.change_requests rc USING (request_id)
                WHERE rem.decision IS NULL AND rem.archived_at IS NULL
                  AND rc.scope_id IN (SELECT scope_id FROM allowed_scopes)
            ),
            category_rows AS (
                SELECT c.key,
                       c.sort_order,
                       count(fp.feature_id)::int AS cnt,
                       coalesce(sum(fp.area_sqm), 0)::double precision AS area,
                       CASE WHEN (SELECT total_count FROM totals) > 0
                            THEN round((count(fp.feature_id)::numeric * 100.0) / (SELECT total_count FROM totals), 1)::double precision
                            ELSE 0::double precision END AS pct
                FROM (VALUES ('transacted', 1), ('untransacted', 2), ('utility', 3)) AS c(key, sort_order)
                LEFT JOIN filtered_parcels fp ON fp.category = c.key
                GROUP BY c.key, c.sort_order
            ),
            district_rows AS (
                SELECT district,
                       count(*) FILTER (WHERE category = 'transacted')::int AS transacted,
                       count(*) FILTER (WHERE category = 'untransacted')::int AS untransacted,
                       count(*) FILTER (WHERE category = 'utility')::int AS utility,
                       count(*)::int AS total,
                       coalesce(sum(area_sqm), 0)::double precision AS area
                FROM filtered_parcels
                GROUP BY district
                ORDER BY total DESC, district ASC
                LIMIT 12
            ),
            landuse_rows AS (
                SELECT coalesce(landuse_type_id, 999) AS code,
                       coalesce(use_label, 'غير محدد') AS label,
                       count(*)::int AS cnt,
                       coalesce(sum(area_sqm), 0)::double precision AS area
                FROM filtered_parcels
                GROUP BY coalesce(landuse_type_id, 999), coalesce(use_label, 'غير محدد')
                ORDER BY cnt DESC, code ASC
                LIMIT 10
            ),
            license_rows AS (
                SELECT license_status AS status,
                       CASE license_status
                           WHEN 1 THEN 'Licensed'
                           WHEN 2 THEN 'Pending Renewal / Review'
                           WHEN 3 THEN 'Renewed & Active'
                           ELSE 'Unlicensed / Reserve'
                       END AS label_en,
                       CASE license_status
                           WHEN 1 THEN 'تراخيص سارية'
                           WHEN 2 THEN 'قيد المراجعة الفنية'
                           WHEN 3 THEN 'مجددة وسارية'
                           ELSE 'غير مصدرة / احتياطي'
                       END AS label_ar,
                       count(*)::int AS cnt
                FROM filtered_parcels
                GROUP BY license_status
                ORDER BY cnt DESC, license_status ASC
            ),
            developer_rows AS (
                SELECT coalesce(nullif(btrim(developer), ''), 'غير مخصص') AS developer,
                       count(*)::int AS cnt,
                       coalesce(sum(area_sqm), 0)::double precision AS area
                FROM filtered_parcels
                WHERE category <> 'untransacted'
                  AND nullif(btrim(developer), '') IS NOT NULL
                GROUP BY coalesce(nullif(btrim(developer), ''), 'غير مخصص')
                ORDER BY area DESC, cnt DESC
                LIMIT 8
            ),
            all_districts AS (
                SELECT DISTINCT district FROM base_parcels ORDER BY district ASC
            ),
            all_landuses AS (
                SELECT DISTINCT coalesce(landuse_type_id, 999) AS code, coalesce(use_label, 'غير محدد') AS label
                FROM base_parcels ORDER BY code ASC
            ),
            parcel_rows AS (
                SELECT feature_id, layer_id, label, district, project, developer, status_id, license_status,
                       category, area_sqm, use_label,
                       public.ST_AsGeoJSON(shape, 9)::jsonb AS geometry
                FROM filtered_parcels
                ORDER BY length(label) ASC, label ASC, feature_id ASC
                LIMIT 500
            )
            SELECT jsonb_build_object(
                'TotalParcels', (SELECT total_count FROM totals),
                'TotalAreaSqM', (SELECT total_area FROM totals),
                'TotalAreaFeddan', (SELECT total_feddan FROM totals),
                'PendingReviewCount', (SELECT cnt FROM pending_reviews),
                'PendingRemovalCount', (SELECT cnt FROM pending_removals),
                'LicensedCount', (SELECT licensed_count FROM totals),
                'LicensedPercent', CASE WHEN (SELECT total_count FROM totals) > 0
                    THEN round(((SELECT licensed_count FROM totals)::numeric * 100.0) / (SELECT total_count FROM totals), 1)::double precision
                    ELSE 0::double precision END,
                'Categories', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'Key', key, 'Count', cnt, 'AreaSqM', area, 'Percent', pct) ORDER BY sort_order) FROM category_rows), '[]'::jsonb),
                'ByDistrict', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'District', district, 'Transacted', transacted, 'Untransacted', untransacted,
                    'Utility', utility, 'Total', total, 'AreaSqM', area)) FROM district_rows), '[]'::jsonb),
                'ByLandUse', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'Code', code, 'Label', label, 'Count', cnt, 'AreaSqM', area)) FROM landuse_rows), '[]'::jsonb),
                'ByLicenseStatus', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'Status', status, 'LabelEn', label_en, 'LabelAr', label_ar, 'Count', cnt)) FROM license_rows), '[]'::jsonb),
                'TopDevelopers', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'Developer', developer, 'Count', cnt, 'AreaSqM', area)) FROM developer_rows), '[]'::jsonb),
                'AllDistricts', coalesce((SELECT jsonb_agg(district ORDER BY district) FROM all_districts), '[]'::jsonb),
                'AllLandUses', coalesce((SELECT jsonb_agg(jsonb_build_object('Code', code, 'Label', label) ORDER BY code) FROM all_landuses), '[]'::jsonb),
                'Parcels', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'FeatureId', feature_id, 'LayerId', layer_id, 'Label', label, 'District', district,
                    'Project', project, 'Developer', developer, 'StatusId', status_id, 'LicenseStatus', license_status,
                    'Category', category, 'AreaSqM', area_sqm, 'UseLabel', use_label,
                    'Geometry', geometry)) FROM parcel_rows), '[]'::jsonb)
            )::text AS "Value"
            """).SingleAsync(token);

        var summary = JsonSerializer.Deserialize<DashboardSummary>(json)!;
        try
        {
            var directRemovals = await database.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value"
                FROM operations.feature_removal_requests fr
                WHERE fr.status = 'pending'
                  AND (fr.scope_id IS NULL OR fr.scope_id IN (
                      SELECT DISTINCT g.scope_id
                      FROM auth.effective_grants g
                      WHERE g.user_id = {Actor} AND g.layer_id = 'cp_parcel' AND g.action = 'View'
                        AND ({scopeId}::uuid IS NULL OR g.scope_id = {scopeId})
                  ))
                """).SingleAsync(token);
            summary = summary with { PendingRemovalCount = summary.PendingRemovalCount + directRemovals };
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.InsufficientPrivilege)
        {
            // Pending migration for operations.feature_removal_requests; base removals count still returned.
        }
        return summary;
    }
}
