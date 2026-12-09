using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Data;

public sealed record LayerSummary(string LayerId, string Label, string GeometryType, int Srid, JsonElement Style);
public sealed record LayerField(string Name, string Label, string Type, bool Nullable, string? Domain);
public sealed record DomainValue(string Domain, int Code, string Label);
public sealed record FeatureSummary(Guid FeatureId, string LayerId, string Label, string? District, string? Project,
    string? ScopeCode = null, string? BusinessId = null, double? AreaSqM = null, string? Developer = null, int? StatusId = null);
public sealed record FeaturePage(long Total, FeatureSummary[] Items);
public sealed record PendingRemovalInfo(Guid RemovalId, string RequestedBy, DateTime RequestedAt, string Reason);
public sealed record FeatureCard(Guid FeatureId, string LayerId, string Label, string? District, string? Project,
    int Srid, JsonElement Attributes, JsonElement? Geometry, string? EwkbHex, long Version)
{
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public PendingRemovalInfo? PendingRemoval { get; init; }
}
public sealed record MapFeature(Guid FeatureId, JsonElement Geometry);
public sealed record LinkedSheetRow(Guid SheetId, string SheetName, string SourceRowKey, JsonElement Values);
public sealed record ApprovedFeatureVersion(long Version, string Operation, DateTimeOffset ApprovedAt,
    string? Details = null, string? ActorName = null);
public readonly record struct MapBounds(double MinX, double MinY, double MaxX, double MaxY);

public sealed class ParcelReads(ACUDDbContext db)
{
    public Task<List<LayerSummary>> LayersAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<LayerSummary>($"""
            SELECT l.layer_id AS "LayerId",l.label AS "Label",l.geometry_type AS "GeometryType",l.srid AS "Srid",l.style AS "Style"
            FROM catalog.layers l
            WHERE EXISTS (SELECT FROM auth.effective_grants g
                WHERE g.user_id={actor} AND g.layer_id=l.layer_id AND g.action='View')
            ORDER BY l.label,l.layer_id
            """).ToListAsync(token);

    public Task<bool> VisibleAsync(Guid actor, Guid feature, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM gis.feature_registry f WHERE f.feature_id={feature} AND NOT f.archived
                AND docs.feature_has_grant(f.feature_id,{actor},'View')) AS "Value"
            """).SingleAsync(token);

    public Task<List<LayerField>> FieldsAsync(Guid actor, string layer, CancellationToken token) =>
        db.Database.SqlQuery<LayerField>($"""
            SELECT field_name AS "Name",label AS "Label",field_type AS "Type",nullable AS "Nullable",domain_name AS "Domain"
            FROM catalog.layer_fields f WHERE f.layer_id={layer} AND EXISTS (
                SELECT FROM auth.effective_grants g WHERE g.user_id={actor} AND g.layer_id=f.layer_id AND g.action='View')
            ORDER BY ordinal
            """).ToListAsync(token);

    public Task<List<DomainValue>> DomainsAsync(Guid actor, string layer, CancellationToken token) =>
        db.Database.SqlQuery<DomainValue>($"""
            SELECT d.domain AS "Domain", d.code AS "Code", d.label AS "Label"
            FROM (
                SELECT 'primary_use' AS domain,code,label FROM ref.primary_use
                UNION ALL SELECT 'secondary_use',code,label FROM ref.secondary_use
            ) d
            WHERE EXISTS (SELECT FROM catalog.layer_fields f JOIN auth.effective_grants g USING (layer_id)
                WHERE f.layer_id={layer} AND g.user_id={actor} AND g.action='View' AND f.domain_name=d.domain)
            ORDER BY d.domain,d.code
            """).ToListAsync(token);

    public Task<FeaturePage> SearchAsync(Guid actor, string query, int page, int size, CancellationToken token) =>
        QueryFeaturesAsync(actor, query, null, null, requireQuery: true, page, size, token);

    public Task<FeaturePage> ListAsync(Guid actor, string? query, Guid? scopeId, string? district, int page, int size,
        CancellationToken token) =>
        QueryFeaturesAsync(actor, query ?? string.Empty, scopeId, district, requireQuery: false, page, size, token);

    private async Task<FeaturePage> QueryFeaturesAsync(Guid actor, string query, Guid? scopeId, string? district,
        bool requireQuery, int page, int size, CancellationToken token)
    {
        var trimmed = query.Trim();
        var filterDistrict = string.IsNullOrWhiteSpace(district) ? null : district.Trim();
        var hasGuid = Guid.TryParse(trimmed, out var parsedUuid);
        var json = await db.Database.SqlQuery<string>($"""
            WITH allowed AS MATERIALIZED (
                SELECT g.layer_id, g.scope_id, s.code AS scope_code
                FROM auth.effective_grants g JOIN auth.scopes s USING (scope_id)
                WHERE g.user_id={actor} AND g.action='View'
                  AND ({scopeId}::uuid IS NULL OR g.scope_id={scopeId})
            ), visible AS MATERIALIZED (
                SELECT f.feature_id, f.layer_id,
                    coalesce(nullif(f.label,''), f."OBJECTID"::text) AS label,
                    f.district, f.project,
                    (SELECT string_agg(DISTINCT a.scope_code, ',' ORDER BY a.scope_code)
                     FROM auth.feature_scopes s JOIN allowed a USING (scope_id)
                     WHERE s.feature_id=f.feature_id AND a.layer_id=f.layer_id) AS scope_code,
                    coalesce(nullif(f.attributes->>'id',''), f."OBJECTID"::text) AS business_id,
                    round(coalesce(nullif((f.attributes->>'total_area')::numeric, 0), public.ST_Area(f.shape)::numeric), 2)::double precision AS area_sqm,
                    nullif(btrim(f.attributes->>'developer_name'), '') AS developer,
                    (f.attributes->>'status_id')::int AS status_id
                FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
                CROSS JOIN (SELECT catalog.search_key({trimmed}) AS key) q
                WHERE NOT r.archived
                  AND (NOT {requireQuery} OR {hasGuid} OR q.key <> '' OR {trimmed} <> '')
                  AND EXISTS (SELECT FROM auth.feature_scopes s JOIN allowed a USING (scope_id)
                    WHERE s.feature_id=f.feature_id AND a.layer_id=f.layer_id)
                  AND ({filterDistrict}::text IS NULL OR f.district = {filterDistrict})
                  AND (
                    {trimmed} = ''
                    OR ({hasGuid} AND f.feature_id = {parsedUuid})
                    OR f."OBJECTID"::text = {trimmed}
                    OR coalesce(f.attributes->>'id','') = {trimmed}
                    OR (q.key <> '' AND (
                        catalog.search_key(f.label) || '|' ||
                        catalog.search_key(f.district) || '|' ||
                        catalog.search_key(f.project) || '|' ||
                        catalog.search_key(coalesce(f.attributes->>'developer_name','')) || '|' ||
                        catalog.search_key(f."OBJECTID"::text) || '|' ||
                        catalog.search_key(coalesce(f.attributes->>'id','')) || '|' ||
                        catalog.search_key(f.feature_id::text)
                    ) LIKE ('%' || q.key || '%'))
                  )
            ), result_page AS (
                SELECT * FROM visible ORDER BY length(label) ASC, label ASC, feature_id ASC
                LIMIT {size} OFFSET {(page-1)*size}
            )
            SELECT jsonb_build_object(
                'Total',(SELECT count(*) FROM visible),
                'Items',coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'FeatureId',feature_id,'LayerId',layer_id,
                    'Label',label,'District',district,'Project',project,
                    'ScopeCode',scope_code,'BusinessId',business_id,
                    'AreaSqM',area_sqm,'Developer',developer,'StatusId',status_id)
                    ORDER BY length(label) ASC, label ASC, feature_id ASC)
                    FROM result_page),'[]'::jsonb)
            )::text AS "Value"
            """).SingleAsync(token);
        return JsonSerializer.Deserialize<FeaturePage>(json)!;
    }

    public Task<List<MapFeature>> InBoundsAsync(Guid actor, string layer, MapBounds bbox, int limit, CancellationToken token,
        Guid? scope = null) =>
        db.Database.SqlQuery<MapFeature>($"""
            WITH envelope AS (SELECT ST_MakeEnvelope({bbox.MinX},{bbox.MinY},{bbox.MaxX},{bbox.MaxY},22992) AS shape),
            allowed AS MATERIALIZED (
                SELECT scope_id FROM auth.effective_grants
                WHERE user_id={actor} AND layer_id={layer} AND action='View'
                    AND ({scope}::uuid IS NULL OR scope_id={scope})
            )
            SELECT f.feature_id AS "FeatureId", ST_AsGeoJSON(f.shape,17)::jsonb AS "Geometry"
            FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id) CROSS JOIN envelope b
            WHERE f.layer_id={layer} AND NOT r.archived AND f.shape && b.shape AND ST_Intersects(f.shape,b.shape)
              AND EXISTS (SELECT FROM auth.feature_scopes s JOIN allowed a USING (scope_id)
                  WHERE s.feature_id=f.feature_id)
            ORDER BY f.label ASC, f.feature_id ASC LIMIT {limit}
            """).ToListAsync(token);

    public Task<double[]?> ExtentAsync(Guid actor, string layer, CancellationToken token, Guid? scope = null) =>
        db.Database.SqlQuery<double[]?>($"""
            WITH area AS (
                SELECT ST_Extent(p.shape) AS box
                FROM catalog.feature_read p JOIN gis.feature_registry f USING (feature_id)
                WHERE p.layer_id={layer} AND NOT f.archived AND docs.feature_has_grant(f.feature_id,{actor},'View')
                    AND ({scope}::uuid IS NULL OR review.can_use({actor},{scope}::uuid,p.layer_id,p.feature_id,'View'))
            )
            SELECT CASE WHEN box IS NOT NULL THEN ARRAY[ST_XMin(box),ST_YMin(box),ST_XMax(box),ST_YMax(box)] END AS "Value"
            FROM area
            """).SingleAsync(token);

    public async Task<FeatureCard?> CardAsync(Guid actor, Guid feature, bool export, CancellationToken token)
    {
        var card = await db.Database.SqlQuery<FeatureCard>($"""
            SELECT f.feature_id AS "FeatureId",f.layer_id AS "LayerId",coalesce(nullif(f.label,''),f."OBJECTID"::text) AS "Label",
                   f.district AS "District", f.project AS "Project", l.srid AS "Srid", f.attributes AS "Attributes",
                   ST_AsGeoJSON(f.shape,17)::jsonb AS "Geometry",encode(ST_AsEWKB(f.shape),'hex') AS "EwkbHex",
                   r.version AS "Version"
            FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
            JOIN catalog.layers l ON l.layer_id=f.layer_id
            WHERE f.feature_id={feature} AND NOT r.archived AND docs.feature_has_grant(f.feature_id,{actor},'View')
              AND (NOT {export} OR docs.feature_has_grant(f.feature_id,{actor},'Export'))
            """).SingleOrDefaultAsync(token);
        if (card is null) return null;

        try
        {
            var pendingRemoval = await db.Database.SqlQuery<PendingRemovalInfo>($"""
                SELECT fr.removal_id AS "RemovalId", u."UserName" AS "RequestedBy", fr.requested_at AS "RequestedAt", fr.reason AS "Reason"
                FROM operations.feature_removal_requests fr
                JOIN auth.users u ON u."Id" = fr.requested_by
                WHERE fr.feature_id = {feature} AND fr.status = 'pending'
                LIMIT 1
                """).SingleOrDefaultAsync(token);
            return pendingRemoval is null ? card : card with { PendingRemoval = pendingRemoval };
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            return card;
        }
    }

    public Task<List<LinkedSheetRow>> LinkedSheetsAsync(Guid actor, Guid feature, int page, int size, CancellationToken token) =>
        db.Database.SqlQuery<LinkedSheetRow>($"""
            SELECT s.sheet_id AS "SheetId",s.name AS "SheetName",r.source_row_key AS "SourceRowKey",r.values_json AS "Values"
            FROM records.feature_sheet_rows link JOIN records.sheet_rows r USING (sheet_row_id)
            JOIN records.sheets s USING (sheet_id) JOIN gis.feature_registry f USING (feature_id)
            WHERE link.feature_id={feature} AND NOT f.archived AND docs.feature_has_grant(link.feature_id,{actor},'View')
            ORDER BY s.sheet_id,r.source_row_key LIMIT {size} OFFSET {(page-1)*size}
            """).ToListAsync(token);

    public Task<string?> ExportGeometryAsync(Guid actor, Guid feature, CancellationToken token) =>
        db.Database.SqlQuery<string?>($"""
            SELECT ST_AsGeoJSON(ST_ForcePolygonCCW(ST_Transform(f.shape,4326)),9,0) AS "Value"
            FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
            WHERE f.feature_id={feature} AND NOT r.archived AND docs.feature_has_grant(f.feature_id,{actor},'View')
              AND docs.feature_has_grant(f.feature_id,{actor},'Export')
            """).SingleOrDefaultAsync(token);

    public Task<List<ApprovedFeatureVersion>> HistoryAsync(Guid actor, Guid feature, int page, int size, CancellationToken token) =>
        db.Database.SqlQuery<ApprovedFeatureVersion>($"""
            WITH published AS (
                SELECT item_id::text AS entry_id,request_id,base_version+1 AS version,operation
                FROM review.change_items WHERE feature_id={feature}
                UNION ALL
                SELECT i.item_id::text,i.request_id,1::bigint,i.operation
                FROM review.published_creations c JOIN review.change_items i USING (item_id)
                WHERE c.feature_id={feature}
                UNION ALL
                SELECT p.feature_id::text,j.publish_request_id,p.published_version,p.operation
                FROM imports.published_features p JOIN imports.jobs j USING (job_id) WHERE p.feature_id={feature}
            ), combined AS (
                SELECT p.entry_id,p.version,p.operation,r.decided_at AS approved_at,
                    r.decision_reason AS details,rev."UserName" AS actor_name
                FROM published p JOIN review.change_requests r USING (request_id)
                LEFT JOIN auth.users rev ON rev."Id"=r.reviewer_id
                JOIN gis.feature_registry f ON f.feature_id={feature}
                WHERE r.status='approved' AND NOT f.archived AND docs.feature_has_grant(f.feature_id,{actor},'View')
                UNION ALL
                SELECT (v.document_id::text || ':' || v.version_no), v.version_no::bigint, 'document_uploaded'::text,
                    v.uploaded_at, (d.title || ' · ' || v.original_filename), u."UserName"
                FROM docs.feature_documents fd
                JOIN docs.documents d USING (document_id)
                JOIN docs.document_versions v USING (document_id)
                LEFT JOIN auth.users u ON u."Id"=v.uploaded_by
                JOIN gis.feature_registry f ON f.feature_id=fd.feature_id
                WHERE fd.feature_id={feature} AND NOT f.archived
                  AND docs.feature_has_grant(f.feature_id,{actor},'View')
                  AND operations.version_available(v.document_id,v.version_no)
            )
            SELECT version AS "Version", operation AS "Operation", approved_at AS "ApprovedAt",
                details AS "Details", actor_name AS "ActorName"
            FROM combined
            ORDER BY approved_at DESC, version DESC, entry_id DESC
            LIMIT {size} OFFSET {(page-1)*size}
            """).ToListAsync(token);
}
