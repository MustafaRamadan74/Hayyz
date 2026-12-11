using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ACUD.Data;

namespace ACUD.Api.Assistant.Layouts;

public sealed record LayoutSlotDefinition(
    string Key,
    string? Label,
    double XPct,
    double YPct,
    double WPct,
    double HPct,
    string MaskBackgroundColor = "#ffffff",
    double FontSizePx = 16,
    int FontWeight = 700,
    string TextColor = "#0f172a");

/// <summary>
/// Overlays fresh deterministic parcel vectors (ST_AsSVG) and live attributes onto preserved official
/// ACUD layout template images (operations.layout_templates) with opaque maskBackgroundColor cover rects
/// and automatic font auto-shrink when text values exceed slot boundaries. Zero AI image generation.
/// </summary>
public static class TemplateOverlayRenderer
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static LayoutSlotDefinition[] ParseSlots(string? slotsJson)
    {
        if (string.IsNullOrWhiteSpace(slotsJson)) return [];
        try
        {
            return JsonSerializer.Deserialize<LayoutSlotDefinition[]>(slotsJson, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static string RenderCompositeSvg(
        LayoutTemplateEntity template,
        SvgParcelGeometryResult parcel,
        bool embedInlineBase64,
        string? imageEndpointUrl)
    {
        var w = Math.Max(400, template.WidthPx);
        var h = Math.Max(400, template.HeightPx);
        var slots = ParseSlots(template.SlotsJson);
        static string enc(string? v) => WebUtility.HtmlEncode(v) ?? string.Empty;

        var href = embedInlineBase64
            ? $"data:{template.MimeType};base64,{Convert.ToBase64String(template.BackgroundBytes)}"
            : (imageEndpointUrl ?? $"/api/v1/layouts/templates/{template.TemplateId}/background");

        var sb = new StringBuilder();
        sb.Append($$"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {{w}} {{h}}" width="100%" style="background:#ffffff;font-family:'Cairo','Noto Sans','Noto Sans Arabic',sans-serif;border:1px solid #cbd5e1;border-radius:8px">
              <image href="{{enc(href)}}" x="0" y="0" width="{{w}}" height="{{h}}" preserveAspectRatio="none"/>
            """);

        foreach (var slot in slots)
        {
            var sx = w * (Math.Clamp(slot.XPct, 0, 98) / 100.0);
            var sy = h * (Math.Clamp(slot.YPct, 0, 98) / 100.0);
            var sw = w * (Math.Clamp(slot.WPct, 2, 100) / 100.0);
            var sh = h * (Math.Clamp(slot.HPct, 2, 100) / 100.0);
            var maskColor = string.IsNullOrWhiteSpace(slot.MaskBackgroundColor) ? "#ffffff" : slot.MaskBackgroundColor;

            // Step 1: Opaque background mask rect covering legacy printed template text
            sb.Append($"""<rect x="{F(sx)}" y="{F(sy)}" width="{F(sw)}" height="{F(sh)}" fill="{enc(maskColor)}" rx="4"/>""");

            if (string.Equals(slot.Key, "map", StringComparison.OrdinalIgnoreCase))
            {
                var mapSvg = SvgMapBuilder.RenderMapViewportSvg(parcel, sw, sh, $"map-{slot.Key}");
                sb.Append($"""<svg x="{F(sx)}" y="{F(sy)}" width="{F(sw)}" height="{F(sh)}">{mapSvg}</svg>""");
                continue;
            }

            var val = ResolveSlotText(slot.Key, parcel);
            if (string.IsNullOrWhiteSpace(val)) continue;

            // Auto-Shrink calculation: estimate character width ~0.56 * fontSizePx so long project names fit cleanly inside sw
            var baseSize = slot.FontSizePx > 0 ? slot.FontSizePx : 16;
            var padding = 16.0;
            var usableW = Math.Max(20.0, sw - padding * 2);
            var estimatedW = val.Length * (baseSize * 0.56);
            var fittedSize = estimatedW > usableW
                ? Math.Max(8.5, baseSize * (usableW / estimatedW))
                : Math.Min(baseSize, sh * 0.55);

            var textY = sy + (sh / 2.0) + (fittedSize * 0.35);
            var textColor = string.IsNullOrWhiteSpace(slot.TextColor) ? "#0f172a" : slot.TextColor;
            sb.Append($"""<text x="{F(sx + padding)}" y="{F(textY)}" font-size="{F(fittedSize)}" font-weight="{slot.FontWeight}" fill="{enc(textColor)}">{enc(val)}</text>""");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string ResolveSlotText(string key, SvgParcelGeometryResult p) => key.Trim().ToLowerInvariant() switch
    {
        "parcel_number" or "parcel" or "code" => $"قطعة / Parcel: {p.ParcelNumber}",
        "district_name" or "district" => p.District ?? "—",
        "project_name" or "project" => p.Project ?? "—",
        "total_area" or "area" => $"{p.AreaSqM:N2} m² ({p.AreaFeddan:0.####} Feddan)",
        "landuse" or "land_use" => $"{p.LandUse ?? "—"}{(string.IsNullOrWhiteSpace(p.Project) ? "" : " · " + p.Project)}",
        "developer" or "developer_name" => $"{p.Developer ?? "Unassigned"} · Lic:{p.LicenseStatus ?? 0}",
        _ => $"{key}: {p.ParcelNumber}"
    };

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
