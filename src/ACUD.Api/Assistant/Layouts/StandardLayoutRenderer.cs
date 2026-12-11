using System.Net;
using System.Text;
using ACUD.Api.Security;

namespace ACUD.Api.Assistant.Layouts;

/// <summary>
/// Renders ACUD standard cartographic SVG layout sheets (Portrait/Landscape) with
/// metric scale bar, coordinate grid, North Arrow, legend, and Cairo Arabic/English metadata.
/// </summary>
public static class StandardLayoutRenderer
{
    public static (string SvgMarkup, int WidthPx, int HeightPx) BuildSvg(
        SvgParcelGeometryResult parcel,
        string orientation,
        bool arabic)
    {
        var landscape = string.Equals(orientation, "landscape", StringComparison.OrdinalIgnoreCase);
        int width = landscape ? 1120 : 794;
        int height = landscape ? 794 : 1120;
        static string enc(string? v) => WebUtility.HtmlEncode(v) ?? string.Empty;

        var mapX = landscape ? 28 : 28;
        var mapY = landscape ? 104 : 112;
        var mapW = landscape ? 690 : 738;
        var mapH = landscape ? 610 : 540;

        var panelX = landscape ? 738 : 28;
        var panelY = landscape ? 104 : 672;
        var panelW = landscape ? 354 : 738;
        var panelH = landscape ? 610 : 388;

        var innerMap = SvgMapBuilder.RenderMapViewportSvg(parcel, mapW, mapH);
        var licText = parcel.LicenseStatus switch
        {
            1 => arabic ? "مرخصة (1)" : "Licensed (1)",
            2 => arabic ? "قيد المراجعة (2)" : "Pending Review (2)",
            3 => arabic ? "مجددة وسارية (3)" : "Renewed Active (3)",
            _ => arabic ? "غير مرخصة (0)" : "Unlicensed (0)"
        };

        var autoTitleSize = parcel.ParcelNumber.Length > 18 ? 19 : 24;
        var devText = parcel.Developer ?? (arabic ? "غير مخصص" : "Unassigned");
        var devFontSize = devText.Length > 34 ? 11 : 13.5;

        var svg = $$"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {{width}} {{height}}" width="100%" style="background:#ffffff;font-family:'Cairo','Noto Sans','Noto Sans Arabic',sans-serif;border:1px solid #cbd5e1;border-radius:8px">
              <rect x="0" y="0" width="{{width}}" height="{{height}}" fill="#ffffff"/>
              <rect x="0" y="0" width="{{width}}" height="84" fill="#0f172a"/>
              <rect x="0" y="80" width="{{width}}" height="4" fill="#dc1f26"/>
              <text x="28" y="34" font-size="12" font-weight="700" fill="#fca5a5">ACUD · Administrative Capital for Urban Development</text>
              <text x="28" y="64" font-size="{{autoTitleSize}}" font-weight="800" fill="#ffffff">{{enc(arabic ? $"اللوحة الهندسية للقطعة {parcel.ParcelNumber}" : $"Official Parcel Layout — {parcel.ParcelNumber}")}}</text>
              <text x="{{width - 28}}" y="54" text-anchor="end" font-size="12" fill="#cbd5e1" font-family="monospace">EPSG:22992 · {{DateTimeOffset.UtcNow:yyyy-MM-dd}}</text>

              <svg x="{{mapX}}" y="{{mapY}}" width="{{mapW}}" height="{{mapH}}">{{innerMap}}</svg>

              <rect x="{{panelX}}" y="{{panelY}}" width="{{panelW}}" height="{{panelH}}" rx="8" fill="#f8fafc" stroke="#cbd5e1" stroke-width="1.2"/>
              <text x="{{panelX + 20}}" y="{{panelY + 32}}" font-size="15" font-weight="800" fill="#dc1f26">{{enc(arabic ? "البيانات الهندسية والمساحية" : "Parcel Specifications & Legend")}}</text>
              <line x1="{{panelX + 18}}" y1="{{panelY + 44}}" x2="{{panelX + panelW - 18}}" y2="{{panelY + 44}}" stroke="#cbd5e1"/>

              <text x="{{panelX + 20}}" y="{{panelY + 72}}" font-size="11.5" fill="#64748b">{{enc(arabic ? "كود القطعة:" : "Parcel Code:")}}</text>
              <text x="{{panelX + 150}}" y="{{panelY + 72}}" font-size="14" font-weight="800" fill="#0f172a" font-family="monospace">{{enc(parcel.ParcelNumber)}}</text>

              <text x="{{panelX + 20}}" y="{{panelY + 104}}" font-size="11.5" fill="#64748b">{{enc(arabic ? "الحي / القطاع:" : "District:")}}</text>
              <text x="{{panelX + 150}}" y="{{panelY + 104}}" font-size="13" font-weight="700" fill="#0f172a">{{enc(parcel.District ?? "—")}}</text>

              <text x="{{panelX + 20}}" y="{{panelY + 136}}" font-size="11.5" fill="#64748b">{{enc(arabic ? "المساحة (م²):" : "Total Area:")}}</text>
              <text x="{{panelX + 150}}" y="{{panelY + 136}}" font-size="14" font-weight="800" fill="#dc1f26" font-family="monospace">{{parcel.AreaSqM:N2}} m²</text>

              <text x="{{panelX + 20}}" y="{{panelY + 168}}" font-size="11.5" fill="#64748b">{{enc(arabic ? "المساحة بالفدان:" : "Area (Feddan):")}}</text>
              <text x="{{panelX + 150}}" y="{{panelY + 168}}" font-size="13.5" font-weight="700" fill="#0f172a" font-family="monospace">{{parcel.AreaFeddan:0.####}} Feddan</text>

              <text x="{{panelX + 20}}" y="{{panelY + 200}}" font-size="11.5" fill="#64748b">{{enc(arabic ? "الاستخدام:" : "Land Use:")}}</text>
              <text x="{{panelX + 150}}" y="{{panelY + 200}}" font-size="13" font-weight="700" fill="#0f172a">{{enc(parcel.LandUse ?? "—")}}</text>

              <text x="{{panelX + 20}}" y="{{panelY + 232}}" font-size="11.5" fill="#64748b">{{enc(arabic ? "المطور:" : "Developer:")}}</text>
              <text x="{{panelX + 150}}" y="{{panelY + 232}}" font-size="{{devFontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}}" font-weight="600" fill="#0f172a">{{enc(devText)}}</text>

              <text x="{{panelX + 20}}" y="{{panelY + 264}}" font-size="11.5" fill="#64748b">{{enc(arabic ? "موقف التراخيص:" : "License Status:")}}</text>
              <text x="{{panelX + 150}}" y="{{panelY + 264}}" font-size="13" font-weight="700" fill="#0f172a">{{enc(licText)}}</text>

              <g transform="translate({{panelX + 20}}, {{panelY + 296}})">
                <rect x="0" y="0" width="16" height="12" fill="#dc1f26" fill-opacity="0.25" stroke="#dc1f26" stroke-width="1.5"/>
                <text x="24" y="10" font-size="11" fill="#334155">{{enc(arabic ? "القطعة المستهدفة" : "Target Parcel")}}</text>
                <rect x="150" y="0" width="16" height="12" fill="#e2e8f0" stroke="#94a3b8" stroke-width="1"/>
                <text x="174" y="10" font-size="11" fill="#334155">{{enc(arabic ? "القطع المجاورة" : "Adjacent Parcels")}}</text>
              </g>
              <text x="{{panelX + 20}}" y="{{panelY + panelH - 18}}" font-size="10" fill="#64748b" font-family="monospace">1 Feddan = 4200.8335 m² · CRS EPSG:22992 Egypt Red Belt</text>
            </svg>
            """;

        return (svg, width, height);
    }

    public static string WrapPrintHtml(string svgMarkup, string orientation, bool arabic)
    {
        var pageRule = string.Equals(orientation, "landscape", StringComparison.OrdinalIgnoreCase) ? "A4 landscape" : "A4 portrait";
        return $$"""
            <!doctype html><html lang="{{(arabic ? "ar" : "en")}}" dir="ltr"><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:; font-src data:;">
            <style>
            {{PdfFonts.CairoStyleRules}}
            @page { size: {{pageRule}}; margin: 8mm; }
            html, body { margin: 0; padding: 0; background: #fff; font-family: 'Cairo', 'Noto Sans', 'Noto Sans Arabic', sans-serif; }
            svg { display: block; width: 100%; height: auto; max-height: 100vh; }
            </style></head><body>{{svgMarkup}}</body></html>
            """;
    }
}
