using System.Globalization;
using System.Net;
using System.Text;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Layouts;

public sealed record ClassifiedMapParcel(string Code, string Path, string Classification, double X, double Y, bool Target);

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
    double? GeometricAreaSqM = null);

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

    public static string ClassificationColor(string code) => code switch
    {
        "utility" => "#ed9a35", "issue" => "#bf353c", "untransacted" => "#5caa56", _ => "#2e75a8"
    };

    public static string RenderMapViewportSvg(SvgParcelGeometryResult g, double width, double height, string elementId = "acud-vector-map")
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
        var textSize = F(Math.Max(2.2, vbWidth * 0.025));

        var sb = new StringBuilder();
        sb.Append($$"""<svg id="{{elementId}}" viewBox="{{F(vbMinX)}} {{F(vbMinY)}} {{F(vbWidth)}} {{F(vbHeight)}}" preserveAspectRatio="xMidYMid meet" width="100%" height="100%" style="background:#f8fafc;border:1px solid #cbd5e1;border-radius:6px">""");

        // Metric coordinate grid lines (EPSG:22992 Eastings & Northings)
        var step = NiceGridStep(vbWidth / 4.0);
        var firstX = Math.Ceiling(vbMinX / step) * step;
        for (var gx = firstX; gx <= vbMinX + vbWidth; gx += step)
        {
            sb.Append($"""<line x1="{F(gx)}" y1="{F(vbMinY)}" x2="{F(gx)}" y2="{F(vbMinY + vbHeight)}" stroke="#e2e8f0" stroke-width="{gridStroke}" stroke-dasharray="{F(step * 0.08)},{F(step * 0.06)}" />""");
            sb.Append($"""<text x="{F(gx + vbWidth * 0.008)}" y="{F(vbMinY + vbHeight - vbHeight * 0.02)}" font-size="{textSize}" fill="#64748b" font-family="monospace">{Math.Round(gx):0}E</text>""");
        }
        var firstY = Math.Ceiling(g.MinY / step) * step;
        for (var gy = firstY; gy <= g.MaxY; gy += step)
        {
            sb.Append($"""<line x1="{F(vbMinX)}" y1="{F(-gy)}" x2="{F(vbMinX + vbWidth)}" y2="{F(-gy)}" stroke="#e2e8f0" stroke-width="{gridStroke}" stroke-dasharray="{F(step * 0.08)},{F(step * 0.06)}" />""");
            sb.Append($"""<text x="{F(vbMinX + vbWidth * 0.012)}" y="{F(-gy - vbHeight * 0.012)}" font-size="{textSize}" fill="#64748b" font-family="monospace">{Math.Round(gy):0}N</text>""");
        }

        // Neighboring parcels
        var shapes = g.ClassifiedParcels ?? [];
        if (shapes.Length > 0)
        {
            foreach (var p in shapes.OrderBy(p => p.Target))
            {
                var fill = ClassificationColor(p.Classification);
                var path = WebUtility.HtmlEncode(p.Path);
                var code = WebUtility.HtmlEncode(p.Code);
                sb.Append($"""<path d="{path}" fill="{fill}" stroke="{(p.Target ? "#102537" : "#ffffff")}" stroke-width="{(p.Target ? strokePrimary : strokeNeighbor)}" fill-rule="evenodd"><title>{code}</title></path>""");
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
        var scaleRatioPct = Math.Clamp((scaleMetres / vbWidth) * 100.0, 12.0, 34.0);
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
                <text x="60" y="12.5" text-anchor="middle" font-size="9" font-weight="600" fill="#ffffff" font-family="monospace">EPSG:22992</text>
              </g>
            </svg>
            """;
    }

    private static double NiceGridStep(double rough)
    {
        if (rough <= 5) return 5;
        if (rough <= 10) return 10;
        if (rough <= 25) return 25;
        if (rough <= 50) return 50;
        if (rough <= 100) return 100;
        if (rough <= 250) return 250;
        return 500;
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
