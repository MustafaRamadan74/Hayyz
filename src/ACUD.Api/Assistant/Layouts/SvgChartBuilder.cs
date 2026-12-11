using System.Globalization;
using System.Net;
using System.Text;
using ACUD.Api.Controllers;

namespace ACUD.Api.Assistant.Layouts;

/// <summary>
/// Generates crisp inline vector SVG charts (Donut & Bar charts) for ACUD PDF Executive Reports.
/// </summary>
public static class SvgChartBuilder
{
    public static string BuildBreakdownBarSvg(AssistantBreakdown[] items, bool arabic)
    {
        if (items.Length == 0) return string.Empty;
        var rows = items.Take(6).ToArray();
        const int width = 560;
        var height = 28 + rows.Length * 32;
        static string enc(string? v) => WebUtility.HtmlEncode(v) ?? string.Empty;
        var sb = new StringBuilder();
        sb.Append($$"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {{width}} {{height}}" style="width:100%;max-height:220px;font-family:'Cairo','Noto Sans',sans-serif">""");
        for (int i = 0; i < rows.Length; i++)
        {
            var y = 14 + i * 32;
            var pct = Math.Clamp(rows[i].Percent, 0, 100);
            var barW = Math.Max(4, pct * 2.6);
            var label = enc(arabic ? rows[i].LabelAr : rows[i].LabelEn);
            var color = (i % 3) switch { 0 => "#dc1f26", 1 => "#0f172a", _ => "#d97706" };
            sb.Append($"""
                <text x="8" y="{y + 13}" font-size="11" fill="#1e293b" font-weight="600">{label}</text>
                <rect x="210" y="{y + 2}" width="260" height="14" rx="4" fill="#e2e8f0"/>
                <rect x="210" y="{y + 2}" width="{barW.ToString("0.#", CultureInfo.InvariantCulture)}" height="14" rx="4" fill="{color}"/>
                <text x="480" y="{y + 13}" font-size="11" fill="#334155" font-weight="700">{pct.ToString("0.#", CultureInfo.InvariantCulture)}%</text>
                """);
        }
        sb.Append("</svg>");
        return sb.ToString();
    }
}
