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
    public const string RegisteredName = "ACUD Standard Map Layout";
    private static readonly Lazy<string> BrandMark = new(() =>
    {
        using var resource = typeof(StandardLayoutRenderer).Assembly.GetManifestResourceStream("ACUD.Api.Assets.Brand.acud-mark-light.png")
            ?? throw new InvalidOperationException("Missing ACUD layout brand mark.");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return Convert.ToBase64String(bytes.ToArray());
    });
    public static (string SvgMarkup, int WidthPx, int HeightPx) BuildSvg(
        SvgParcelGeometryResult parcel, string orientation, bool arabic)
    {
        var landscape = string.Equals(orientation, "landscape", StringComparison.OrdinalIgnoreCase);
        var width = landscape ? 1440 : 1000;
        var height = landscape ? 900 : 1420;
        var mapWidth = landscape ? 1090 : 936;
        var mapHeight = landscape ? 724 : 848;
        var panelX = landscape ? 1140 : 32;
        var panelY = landscape ? 28 : 1030;
        var panelWidth = landscape ? 268 : 936;
        var panelHeight = landscape ? 820 : 358;
        var center = panelX + panelWidth / 2;
        var bodyDir = arabic ? "rtl" : "ltr";
        var legendRight = landscape ? panelX + panelWidth : panelX + 270;
        var legendTitleX = arabic ? legendRight - 21 : panelX + 21;
        var swatchX = arabic ? legendRight - 41 : panelX + 21;
        var legendLabelX = arabic ? swatchX - 9 : swatchX + 29;
        var map = SvgMapBuilder.RenderMapViewportSvg(parcel, mapWidth, mapHeight);
        var pieces = parcel.ClassifiedParcels ?? [];
        var legend = new[]
        {
            (Key: "transacted", Label: arabic ? "متعامل عليها" : "Transacted"),
            (Key: "untransacted", Label: arabic ? "لم يتم التعامل عليها" : "Untransacted"),
            (Key: "issue", Label: arabic ? "تعثر أو مخالفة مسجلة" : "Recorded issue"),
            (Key: "utility", Label: arabic ? "خدمات ومرافق" : "Utilities and services")
        };
        var details = new StringBuilder();
        var pie = new StringBuilder();
        var offset = 0.0;
        const double circumference = 2 * Math.PI * 38;
        var pieX = landscape ? center : panelX + 370;
        var pieY = panelY + (landscape ? 423 : 156);
        for (var i = 0; i < legend.Length; i++)
        {
            var (key, label) = legend[i];
            var count = pieces.Count(item => item.Classification == key);
            var percentage = pieces.Length == 0 ? 0.0 : 100.0 * count / pieces.Length;
            var color = SvgMapBuilder.ClassificationColor(key);
            var y = panelY + 188 + i * 29;
            details.Append($"""<rect x="{swatchX}" y="{y - 13}" width="20" height="15" fill="{color}"/><text x="{legendLabelX}" y="{y}" text-anchor="start" direction="{bodyDir}" font-size="13" fill="#111827">{Enc(label)} · {count} ({percentage:0.#}%)</text>""");
            var length = circumference * percentage / 100;
            if (length > 0)
            {
                pie.Append($"""<circle cx="{pieX}" cy="{pieY}" r="38" fill="none" stroke="{color}" stroke-width="24" stroke-dasharray="{F(length)} {F(circumference-length)}" stroke-dashoffset="{F(-offset)}" transform="rotate(-90 {pieX} {pieY})"/>""");
                offset += length;
            }
        }
        var metaX = arabic ? panelX + panelWidth - 20 : landscape ? panelX + 20 : panelX + 520;
        var metaY = panelY + (landscape ? 523 : 125);
        var observedArea = parcel.GeometricAreaSqM is double measured ? $"{measured:N2} m²" : "—";
        var markup = $$"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {{width}} {{height}}" width="100%" style="background:#fff;font-family:'Cairo','Noto Sans Arabic',sans-serif;color:#111827">
              <rect x="10" y="10" width="{{width-20}}" height="{{height-20}}" fill="white" stroke="#151515" stroke-width="2"/>
              <rect x="20" y="20" width="{{width-40}}" height="{{height-40}}" fill="none" stroke="#151515"/>
              <rect x="32" y="28" width="{{mapWidth}}" height="94" fill="#fafafa" stroke="#151515"/>
              <text x="{{32+mapWidth/2}}" y="66" text-anchor="middle" direction="{{bodyDir}}" font-size="26" font-weight="800">{{Enc(arabic ? "خريطة تصنيف الأراضي وموقفها بالمشروع" : "Land classification and parcel status")}}</text>
              <text x="{{32+mapWidth/2}}" y="98" text-anchor="middle" direction="{{bodyDir}}" font-size="15" font-weight="600">{{Enc(parcel.District ?? "")}} · {{Enc(parcel.ParcelNumber)}} · EPSG:22992</text>
              <svg x="32" y="140" width="{{mapWidth}}" height="{{mapHeight}}">{{map}}</svg>
              <rect x="32" y="140" width="{{mapWidth}}" height="{{mapHeight}}" fill="none" stroke="#151515"/>
              <rect x="{{panelX}}" y="{{panelY}}" width="{{panelWidth}}" height="{{panelHeight}}" fill="#fcfcfc" stroke="#151515"/>
              <image x="{{center-51}}" y="{{panelY+8}}" width="102" height="43" href="data:image/png;base64,{{BrandMark.Value}}" />
              <text x="{{center}}" y="{{panelY+60}}" text-anchor="middle" direction="{{bodyDir}}" font-size="12">{{Enc(arabic ? "شركة العاصمة الإدارية للتنمية العمرانية" : "Administrative Capital for Urban Development")}}</text>
              <line x1="{{panelX}}" y1="{{panelY+77}}" x2="{{panelX+panelWidth}}" y2="{{panelY+77}}" stroke="#333"/>
              <text x="{{center}}" y="{{panelY+105}}" text-anchor="middle" font-size="13" font-weight="700">{{Enc(arabic ? "شمال" : "North")}}</text>
              <g transform="translate({{center}},{{panelY+130}})" stroke="#111827" stroke-width="1.3"><circle r="15" fill="white"/><path d="M 0 -24 L 4 -4 L 24 0 L 4 4 L 0 24 L -4 4 L -24 0 L -4 -4 Z" fill="#111827"/><path d="M 0 -24 L 4 -4 L 0 0 Z M 0 0 L 4 4 L 0 24 Z" fill="white"/><circle r="2.4" fill="white"/></g>
              <text x="{{legendTitleX}}" y="{{panelY+166}}" direction="{{bodyDir}}" font-size="17" font-weight="750">{{Enc(arabic ? "مفتاح الخريطة" : "Map legend")}}</text>
              {{details}}
              {{pie}}
              <text x="{{pieX}}" y="{{pieY+5}}" text-anchor="middle" font-size="15" font-weight="750">{{pieces.Length}}</text>
              <g transform="translate({{metaX}},{{metaY}})" direction="{{bodyDir}}" text-anchor="start">
                <text x="0" y="0" font-size="17" font-weight="750">{{Enc(arabic ? "بيانات اللوحة" : "Sheet information")}}</text>
                <text x="0" y="30" font-size="13">{{Enc(arabic ? "رقم القطعة" : "Parcel")}} · {{Enc(parcel.ParcelNumber)}}</text>
                <text x="0" y="55" font-size="12">{{Enc(arabic ? "المساحة المسجّلة" : "Recorded area")}} · {{parcel.AreaSqM:N2}} m²</text>
                <text x="0" y="80" font-size="12">{{Enc(arabic ? "مساحة الشكل" : "Geometry area")}} · {{Enc(observedArea)}}</text>
                <text x="0" y="105" font-size="12">EPSG:22992 · {{DateTimeOffset.UtcNow:yyyy-MM-dd}}</text>
              </g>
            </svg>
            """;
        return (markup, width, height);
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);
    private static string F(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);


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
