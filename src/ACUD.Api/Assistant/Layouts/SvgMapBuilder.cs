using System.Globalization;
using System.Net;
using System.Text;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Layouts;

public sealed record ClassifiedMapParcel(string Code, string Path, string Classification, double X, double Y, bool Target,
    double Area = 0, Guid FeatureId = default, int LicenseStatus = 0);

public sealed record SvgParcelGeometryResult(
    Guid FeatureId,
    string ParcelNumber,
    string? District,
    string? Project,
    string? Developer,
    string? LandUse,
    double AreaSqM,
    double AreaFeddan,
    int? LicenseStatus,
    double MinX,
    double MinY,
    double MaxX,
    double MaxY,
    string TargetSvgPath,
    string[] NeighborSvgPaths,
    ClassifiedMapParcel[]? ClassifiedParcels = null,
    double? GeometricAreaSqM = null, int Srid = 22992, string[]? RoadPaths = null, bool IsGroup = false);

/// <summary>
/// Extracts true EPSG:22992 PostGIS vector geometries via ST_AsSVG and renders scale-accurate
/// cartographic SVG maps with coordinate gridlines, North Arrow, and calibrated metric Scale Bar.
/// </summary>
public sealed class SvgMapBuilder(ACUDDbContext db)
{
    public async Task<SvgParcelGeometryResult?> LoadParcelSvgAsync(Guid actor, string parcelQueryOrId, CancellationToken token)
    {
        var q = parcelQueryOrId.Trim();
        var isGuid = Guid.TryParse(q, out var parsedId);

        var row = await db.Database.SqlQuery<ParcelSvgRow>($"""
            WITH scored AS MATERIALIZED (SELECT * FROM gis.parcel_health_scores({actor})), target AS (
                SELECT p.feature_id,
                       coalesce(nullif(btrim(p.label), ''), p."OBJECTID"::text) AS parcel_number,
                       coalesce(nullif(btrim(p.district), ''), 'غير محدد') AS district,
                       p.project AS project_name,
                       p.attributes->>'developer_name' AS developer_name,
                       coalesce(nullif(btrim(pu.label), ''), 'غير محدد') AS land_use,
                       round(coalesce(nullif((p.attributes->>'total_area')::numeric, 0), public.ST_Area(p.shape))::numeric, 2)::double precision AS area_sqm,
                       coalesce((p.attributes->>'license_status')::int, 0) AS license_status,
                       p.shape,
                       public.ST_Expand(p.shape, greatest(25.0, (public.ST_XMax(p.shape) - public.ST_XMin(p.shape)) * 0.45)) AS view_box
                FROM catalog.feature_read p
                JOIN gis.feature_registry r USING (feature_id)
                LEFT JOIN ref.primary_use pu ON pu.code = (p.attributes->>'landuse_type_id')::int
                WHERE NOT r.archived AND p.layer_id = 'cp_parcel'
                  AND docs.feature_has_grant(p.feature_id, {actor}, 'View')
                  AND (
                      ({isGuid} AND p.feature_id = {parsedId})
                      OR catalog.normalize_ar(p.label) = catalog.normalize_ar({q})
                      OR catalog.normalize_ar(p.label) LIKE '%' || catalog.normalize_ar({q}) || '%'
                  )
                ORDER BY CASE WHEN catalog.normalize_ar(p.label) = catalog.normalize_ar({q}) THEN 0 ELSE 1 END,
                         length(p.label) ASC, p.feature_id
                LIMIT 1
            ), map_parcels AS MATERIALIZED (
                SELECT n.feature_id, coalesce(n.label, n."OBJECTID"::text) AS code, n.shape,
                       CASE WHEN s.category='utility' THEN 'utility'
                            WHEN coalesce((n.attributes->>'status_id')::int, 0)=3 OR s.violation_status>0 THEN 'issue'
                            WHEN s.category='untransacted' THEN 'untransacted'
                            ELSE 'transacted' END AS classification
                FROM catalog.feature_read n JOIN scored s USING(feature_id) CROSS JOIN target t
                WHERE n.shape IS NOT NULL AND NOT public.ST_IsEmpty(n.shape)
                  AND (n.feature_id=t.feature_id OR (t.district <> 'غير محدد' AND n.district=t.district)
                       OR (t.district = 'غير محدد' AND n.shape && t.view_box))
            ), map_bounds AS (
                SELECT public.ST_Expand(public.ST_Extent(shape)::geometry, 18) AS extent FROM map_parcels
            )
            SELECT t.feature_id AS "FeatureId",
                   t.parcel_number AS "ParcelNumber",
                   t.district AS "District",
                   t.project_name AS "Project",
                   t.developer_name AS "Developer",
                   t.land_use AS "LandUse",
                   t.area_sqm AS "AreaSqM",
                   public.ST_Area(t.shape)::double precision AS "GeometricAreaSqM",
                   t.license_status AS "LicenseStatus",
                   public.ST_XMin(coalesce(b.extent,t.view_box))::double precision AS "MinX",
                   public.ST_YMin(coalesce(b.extent,t.view_box))::double precision AS "MinY",
                   public.ST_XMax(coalesce(b.extent,t.view_box))::double precision AS "MaxX",
                   public.ST_YMax(coalesce(b.extent,t.view_box))::double precision AS "MaxY",
                   public.ST_AsSVG(t.shape, 0, 2) AS "TargetSvgPath",
                   coalesce((
                       SELECT jsonb_agg(jsonb_build_object(
                           'Code', n.code, 'Path', public.ST_AsSVG(n.shape,0,2), 'Classification', n.classification,
                           'X', public.ST_X(public.ST_PointOnSurface(n.shape)), 'Y', public.ST_Y(public.ST_PointOnSurface(n.shape)),
                           'Target', n.feature_id=t.feature_id) ORDER BY n.code)::text FROM map_parcels n
                   ), '[]') AS "NeighborsJson"
            FROM target t CROSS JOIN map_bounds b
            """).SingleOrDefaultAsync(token);

        if (row is null || string.IsNullOrWhiteSpace(row.TargetSvgPath))
            return null;

        var classified = System.Text.Json.JsonSerializer.Deserialize<ClassifiedMapParcel[]>(row.NeighborsJson) ?? [];
        return new SvgParcelGeometryResult(
            row.FeatureId,
            row.ParcelNumber,
            row.District,
            row.Project,
            row.Developer,
            row.LandUse,
            row.AreaSqM,
            Math.Round(row.AreaSqM / 4200.8335, 4),
            row.LicenseStatus,
            row.MinX,
            row.MinY,
            row.MaxX,
            row.MaxY,
            row.TargetSvgPath,
            classified.Where(p => !p.Target).Select(p => p.Path).ToArray(), classified, row.GeometricAreaSqM);
    }

    public async Task<SvgParcelGeometryResult?> LoadLayoutAsync(Guid actor, string target, CancellationToken token)
    {
        const string prefix = "selection:";
        if (target.StartsWith(prefix, StringComparison.Ordinal))
        {
            if (!Guid.TryParse(target[prefix.Length..], out var id)) return null;
            var selection = await db.Database.SqlQuery<LayoutSelection>($"""
                SELECT feature_ids AS "FeatureIds",title AS "Title"
                FROM operations.assistant_layout_selections WHERE selection_id={id} AND actor_id={actor}
                """).SingleOrDefaultAsync(token);
            return selection is null ? null : await LoadLayoutForFeaturesAsync(actor, selection.FeatureIds, selection.Title, token);
        }
        return await LoadLayoutCoreAsync(actor, target, null, token);
    }

    public async Task<string> SaveSelectionAsync(Guid actor, Guid[] featureIds, string title, CancellationToken token)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO operations.assistant_layout_selections(selection_id,actor_id,feature_ids,title)
            VALUES ({id},{actor},{featureIds},{title})
            """, token);
        return $"selection:{id:D}";
    }

    public Task<SvgParcelGeometryResult?> LoadLayoutForFeaturesAsync(Guid actor, Guid[] featureIds, string title, CancellationToken token) =>
        featureIds.Length == 0 ? Task.FromResult<SvgParcelGeometryResult?>(null)
            : LoadLayoutCoreAsync(actor, title, featureIds.Distinct().ToArray(), token);

    private async Task<SvgParcelGeometryResult?> LoadLayoutCoreAsync(Guid actor, string target, Guid[]? featureIds, CancellationToken token)
    {
        var isDistrict = featureIds is null && target.StartsWith("district:", StringComparison.OrdinalIgnoreCase);
        var isPortfolio = featureIds is null && target.Equals("portfolio:all", StringComparison.OrdinalIgnoreCase);
        var isGroup = featureIds is not null || isPortfolio || isDistrict || target.Contains(',');
        var requested = (isDistrict ? target["district:".Length..] : target).Trim();
        var labels = requested.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var district = isDistrict ? requested : null;
        var exactIds = featureIds ?? [];

        var raw = await db.Database.SqlQuery<string>($"""
            WITH classified AS MATERIALIZED (
                SELECT p.feature_id, p.label, p.district, p.project,
                    p.attributes->>'developer_name' AS developer,
                    coalesce(nullif(p.attributes->>'total_area','')::double precision, public.ST_Area(p.shape)) AS recorded,
                    p.shape, s.license_status,
                    CASE WHEN s.category='utility' THEN 'utility'
                         WHEN coalesce((p.attributes->>'status_id')::int,0)=3 OR s.violation_status>0 THEN 'issue'
                         WHEN s.category='untransacted' THEN 'untransacted'
                         ELSE 'transacted' END AS classification
                FROM catalog.feature_read p JOIN gis.feature_registry r USING(feature_id)
                JOIN gis.parcel_health_scores({actor}) s USING(feature_id)
                WHERE p.layer_id='cp_parcel' AND NOT r.archived AND p.shape IS NOT NULL
                  AND docs.feature_has_grant(p.feature_id,{actor},'View')
                  AND CASE WHEN cardinality({exactIds})>0 THEN p.feature_id=ANY({exactIds}) WHEN {isPortfolio} THEN true WHEN {district}::text IS NOT NULL THEN
                    catalog.normalize_ar(p.district)=catalog.normalize_ar(catalog.resolve_alias('district',{district}))
                    OR catalog.normalize_ar(p.district) LIKE '%' || catalog.normalize_ar({district}) || '%'
                  ELSE EXISTS (
                    SELECT FROM unnest({labels}) AS requested_label
                    WHERE p.feature_id::text=requested_label OR catalog.normalize_ar(p.label)=catalog.normalize_ar(requested_label)
                  ) END
            ), coordinates AS (
                SELECT public.ST_SetSRID(public.ST_Extent(shape)::geometry,22992) AS bounds FROM classified
            ), roads AS (
                SELECT public.ST_AsSVG(public.ST_Intersection(p.shape,public.ST_Expand(c.bounds,20)),0,2) AS path
                FROM catalog.feature_read p JOIN gis.feature_registry r USING(feature_id) CROSS JOIN coordinates c
                WHERE NOT r.archived AND p.layer_id ~* '(^|_)(road|roads|street|streets)($|_)'
                  AND public.ST_GeometryType(p.shape) IN ('ST_LineString','ST_MultiLineString')
                  AND p.shape && public.ST_Expand(c.bounds,20)
                  AND docs.feature_has_grant(p.feature_id,{actor},'View')
            )
            SELECT jsonb_build_object(
                'ParcelNumber', CASE WHEN {isGroup} THEN {requested} ELSE (SELECT min(label) FROM classified) END,
                'District', CASE WHEN count(DISTINCT district)=1 THEN min(district) END,
                'Project', CASE WHEN count(DISTINCT project)=1 THEN min(project) END,
                'Developer', CASE WHEN count(DISTINCT developer)=1 THEN min(developer) END,
                'AreaSqM', sum(recorded),
                'GeometricAreaSqM', sum(public.ST_Area(shape)),
                'MinX', min(public.ST_XMin(shape))-20, 'MinY', min(public.ST_YMin(shape))-20,
                'MaxX', max(public.ST_XMax(shape))+20, 'MaxY', max(public.ST_YMax(shape))+20,
                'RoadPaths', coalesce((SELECT jsonb_agg(path) FROM roads WHERE nullif(path,'') IS NOT NULL),'[]'),
                'ClassifiedParcels', jsonb_agg(jsonb_build_object(
                    'Code', label, 'Path', public.ST_AsSVG(shape,0,2), 'Classification', classification,
                    'X', public.ST_X(public.ST_PointOnSurface(shape)), 'Y', public.ST_Y(public.ST_PointOnSurface(shape)),
                    'Area', public.ST_Area(shape), 'FeatureId', feature_id, 'LicenseStatus', license_status,
                    'Target', NOT {isGroup}) ORDER BY label)
                )::text AS "Value"
            FROM classified
            HAVING count(*) > 0 AND CASE WHEN cardinality({exactIds})>0 THEN count(*)=cardinality({exactIds})
                ELSE {isPortfolio} OR {isDistrict} OR count(*)=cardinality({labels}) END
            """).SingleOrDefaultAsync(token);

        if (raw is null) return null;
        var row = System.Text.Json.JsonSerializer.Deserialize<LayoutRow>(raw)!;
        var pieces = row.ClassifiedParcels;
        var area = Math.Round(row.AreaSqM, 2);
        return new(pieces[0].FeatureId, row.ParcelNumber, row.District, row.Project, row.Developer, null, area,
            Math.Round(area / 4200.8335, 4), null, row.MinX, row.MinY, row.MaxX, row.MaxY, pieces[0].Path,
            [], pieces, Math.Round(row.GeometricAreaSqM, 2), 22992, row.RoadPaths, isGroup);
    }

    private sealed record LayoutSelection(Guid[] FeatureIds, string Title);

    private sealed record LayoutRow(string ParcelNumber, string? District, string? Project, string? Developer,
        double AreaSqM, double GeometricAreaSqM, double MinX, double MinY, double MaxX, double MaxY,
        string[] RoadPaths, ClassifiedMapParcel[] ClassifiedParcels);

    public static string ClassificationColor(string code) => code switch
    {
        "utility" => "#f3a63b", "issue" => "#d13b3b", "untransacted" => "#74b961", _ => "#3b7db8"
    };

    public static string RenderMapViewportSvg(SvgParcelGeometryResult g, double width, double height, string elementId = "acud-vector-map", bool sheetGrid = false)
    {
        var spanX = Math.Max(10.0, g.MaxX - g.MinX);
        var spanY = Math.Max(10.0, g.MaxY - g.MinY);

        // Preserve uniform metric aspect ratio inside viewport box
        var boxAspect = width / height;
        double vbMinX = g.MinX, vbWidth = spanX, vbHeight = spanY, vbMinY = -g.MaxY;
        if (spanX / spanY > boxAspect)
        {
            var neededY = spanX / boxAspect;
            var padY = (neededY - spanY) / 2.0;
            vbMinY = -(g.MaxY + padY);
            vbHeight = neededY;
        }
        else
        {
            var neededX = spanY * boxAspect;
            var padX = (neededX - spanX) / 2.0;
            vbMinX = g.MinX - padX;
            vbWidth = neededX;
        }

        // Compute clean PostGIS ST_AsSVG stroke scaled to viewBox units
        var strokePrimary = F(Math.Max(0.4, vbWidth * 0.009));
        var strokeNeighbor = F(Math.Max(0.25, vbWidth * 0.004));
        var gridStroke = F(Math.Max(0.15, vbWidth * 0.002));
        var textSize = F(vbWidth * 0.011);

        var sb = new StringBuilder();
        sb.Append($$"""<svg id="{{elementId}}" viewBox="{{F(vbMinX)}} {{F(vbMinY)}} {{F(vbWidth)}} {{F(vbHeight)}}" preserveAspectRatio="xMidYMid meet" width="100%" height="100%" style="background:#fff;border:1px solid #475569">""");

        // Metric coordinate grid in the source geometry's projected CRS.
        var ticks = new StringBuilder();
        var step = NiceGridStep(vbWidth / 4.0);
        var firstX = Math.Ceiling(vbMinX / step) * step;
        for (var gx = firstX; gx <= vbMinX + vbWidth; gx += step)
        {
            sb.Append($"""<line x1="{F(gx)}" y1="{F(vbMinY)}" x2="{F(gx)}" y2="{F(vbMinY + vbHeight)}" stroke="#e2e8f0" stroke-width="{gridStroke}" stroke-dasharray="{F(step * 0.08)},{F(step * 0.06)}" />""");
            if (sheetGrid)
            {
                var x = F((gx - vbMinX) * width / vbWidth);
                ticks.Append($"""<text x="{x}" y="13" text-anchor="middle">{gx:0} E</text><text x="{x}" y="{F(height + 31)}" text-anchor="middle">{gx:0} E</text>""");
            }
            else
                sb.Append($"""<text x="{F(gx + vbWidth * 0.008)}" y="{F(vbMinY + vbHeight - vbHeight * 0.02)}" font-size="{textSize}" fill="#64748b" font-family="monospace">{gx:0} E</text>""");
        }
        var firstY = Math.Ceiling((-vbMinY - vbHeight) / step) * step;
        for (var gy = firstY; gy <= -vbMinY; gy += step)
        {
            sb.Append($"""<line x1="{F(vbMinX)}" y1="{F(-gy)}" x2="{F(vbMinX + vbWidth)}" y2="{F(-gy)}" stroke="#e2e8f0" stroke-width="{gridStroke}" stroke-dasharray="{F(step * 0.08)},{F(step * 0.06)}" />""");
            if (sheetGrid)
            {
                var y = F(18 + (-gy - vbMinY) * height / vbHeight);
                ticks.Append($"""<text transform="translate(-11,{y}) rotate(-90)" text-anchor="middle">{gy:0} N</text><text transform="translate({F(width + 15)},{y}) rotate(-90)" text-anchor="middle">{gy:0} N</text>""");
            }
            else
                sb.Append($"""<text x="{F(vbMinX + vbWidth * 0.012)}" y="{F(-gy - vbHeight * 0.012)}" font-size="{textSize}" fill="#64748b" font-family="monospace">{gy:0} N</text>""");
        }

        // Neighboring parcels
        foreach (var road in g.RoadPaths ?? [])
        {
            var path = WebUtility.HtmlEncode(road);
            sb.Append($"""<path d="{path}" fill="none" stroke="#94a3b8" stroke-width="{F(vbWidth*.007)}" stroke-linecap="round"/><path d="{path}" fill="none" stroke="#f8fafc" stroke-width="{F(vbWidth*.004)}" stroke-linecap="round"/>""");
        }

        var shapes = g.ClassifiedParcels ?? [];
        if (shapes.Length > 0)
        {
            foreach (var p in shapes.OrderBy(p => p.Target))
            {
                var fill = ClassificationColor(p.Classification);
                var path = WebUtility.HtmlEncode(p.Path);
                var code = WebUtility.HtmlEncode(p.Code);
                sb.Append($"""<path d="{path}" fill="{fill}" stroke="{(p.Target ? "#102537" : "#ffffff")}" stroke-width="{(p.Target ? strokePrimary : strokeNeighbor)}" fill-rule="evenodd"><title>{code}</title></path>""");
                if (shapes.Length <= 35)
                    sb.Append($"""<text x="{F(p.X)}" y="{F(-p.Y)}" text-anchor="middle" dominant-baseline="central" font-size="{F(Math.Clamp(vbWidth * (p.Target ? .018 : .011), 2.0, 8.0))}" font-weight="700" fill="white">{code}</text>""");
            }
        }
        else
        {
            foreach (var np in g.NeighborSvgPaths)
                sb.Append($"""<path d="{WebUtility.HtmlEncode(np)}" fill="#e2e8f0" stroke="#94a3b8" stroke-width="{strokeNeighbor}" fill-rule="evenodd"/>""");
            sb.Append($"""<path d="{WebUtility.HtmlEncode(g.TargetSvgPath)}" fill="#2e75a8" stroke="#102537" stroke-width="{strokePrimary}" fill-rule="evenodd"/>""");
        }
        sb.Append("</svg>");

        // Overlay crisp UI HUD controls (North Arrow + Metric Scale Bar + CRS tag) cleanly inside a relative SVG wrapper!
        var scaleMetres = NiceGridStep(vbWidth * 0.24);
        var scaleRatioPct = scaleMetres / vbWidth * 100.0;
        if (sheetGrid)
        {
            var scalePixels = width * scaleRatioPct / 100;
            return $$"""
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="-20 0 {{F(width + 40)}} {{F(height + 36)}}" width="100%" height="100%">
                  <g font-family="monospace" font-size="10" fill="#334155">{{ticks}}</g>
                  <svg x="0" y="18" width="{{F(width)}}" height="{{F(height)}}">{{sb}}</svg>
                  <rect x="0" y="18" width="{{F(width)}}" height="{{F(height)}}" fill="none" stroke="#475569"/>
                  <g transform="translate(12,{{F(height - 2)}})">
                    <rect width="{{F(scalePixels + 52)}}" height="16" fill="white" opacity=".92"/>
                    <path d="M 5 5 V 11 H {{F(5 + scalePixels)}} V 5" fill="none" stroke="#0f172a" stroke-width="1.5"/>
                    <text x="{{F(10 + scalePixels)}}" y="12" font-size="10" fill="#0f172a">{{scaleMetres:0}} m</text>
                  </g>
                </svg>
                """;
        }
        return $$"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {{F(width)}} {{F(height)}}" width="100%" height="100%" style="display:block">
              <g><svg x="0" y="0" width="{{F(width)}}" height="{{F(height)}}">{{sb}}</svg></g>
              <g transform="translate({{F(width - 48)}}, 16)">
                <circle cx="18" cy="18" r="16" fill="#ffffff" fill-opacity="0.92" stroke="#cbd5e1" stroke-width="1"/>
                <polygon points="18,6 23,24 18,20 13,24" fill="#dc1f26"/>
                <text x="18" y="31" text-anchor="middle" font-size="8" font-weight="800" fill="#0f172a" font-family="sans-serif">N</text>
              </g>
              <g transform="translate(14, {{F(height - 34)}})">
                <rect x="0" y="0" width="{{F(width * scaleRatioPct / 100.0 + 52)}}" height="22" rx="4" fill="#ffffff" fill-opacity="0.92" stroke="#cbd5e1"/>
                <line x1="8" y1="14" x2="{{F(8 + width * scaleRatioPct / 100.0)}}" y2="14" stroke="#0f172a" stroke-width="2.5"/>
                <line x1="8" y1="9" x2="8" y2="16" stroke="#0f172a" stroke-width="2"/>
                <line x1="{{F(8 + width * scaleRatioPct / 100.0)}}" y1="9" x2="{{F(8 + width * scaleRatioPct / 100.0)}}" y2="16" stroke="#0f172a" stroke-width="2"/>
                <text x="{{F(14 + width * scaleRatioPct / 100.0)}}" y="15" font-size="10" font-weight="700" fill="#0f172a" font-family="monospace">{{scaleMetres:0}} m</text>
              </g>
              <g transform="translate({{F(width - 134)}}, {{F(height - 30)}})">
                <rect x="0" y="0" width="120" height="18" rx="4" fill="#0f172a" fill-opacity="0.82"/>
                <text x="60" y="12.5" text-anchor="middle" font-size="9" font-weight="600" fill="#ffffff" font-family="monospace">EPSG:{{g.Srid}}</text>
              </g>
            </svg>
            """;
    }

    private static double NiceGridStep(double rough)
    {
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, rough))));
        return new[] { 1d, 2d, 2.5d, 5d, 10d }.Select(step => magnitude * step).First(step => step >= rough);
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private sealed record ParcelSvgRow(
        Guid FeatureId,
        string ParcelNumber,
        string District,
        string? Project,
        string? Developer,
        string LandUse,
        double AreaSqM,
        double GeometricAreaSqM,
        int LicenseStatus,
        double MinX,
        double MinY,
        double MaxX,
        double MaxY,
        string TargetSvgPath,
        string NeighborsJson);
}
