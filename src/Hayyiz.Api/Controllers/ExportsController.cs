using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hayyiz.Api.Controllers;

[ApiController]
[Route("api/v1/exports")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExportsController(ParcelReads parcels, IAuthorizationService authorization, IHttpClientFactory clients) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Export([FromQuery] Guid featureId, [FromQuery] string format, CancellationToken token)
    {
        if (format is not ("csv" or "pdf" or "geojson")) return BadRequest(new { message = "Select csv, pdf or geojson." });
        var resource = new FeatureResource(featureId);
        if (!(await authorization.AuthorizeAsync(User, resource, nameof(AccessAction.View))).Succeeded) return NotFound();
        if (!(await authorization.AuthorizeAsync(User, resource, nameof(AccessAction.Export))).Succeeded) return Forbid();
        var actor = SessionAuthentication.UserId(User);
        var card = await parcels.CardAsync(actor, featureId, export: true, token);
        if (card is null) return NotFound();
        var fields = Summary(card);
        switch (format)
        {
            case "csv":
                var csv = string.Join(",",fields.Select(field => CsvCell(field.Key))) + "\r\n"
                    + string.Join(",",fields.Select(field => CsvCell(field.Value))) + "\r\n";
                return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(),
                    "text/csv; charset=utf-8", "parcel.csv");
            case "geojson":
                var wgs84 = await parcels.ExportGeometryAsync(actor, featureId, token);
                using (var geometry = JsonDocument.Parse(wgs84 ?? "null"))
                    return File(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        type = "Feature", id = featureId, geometry = geometry.RootElement,
                        properties = fields.ToDictionary(field => field.Key, field => field.Value)
                    }), "application/geo+json", "parcel.geojson");
            default:
                try
                {
                    var printer = clients.CreateClient("parcel-pdf");
                    if (printer.BaseAddress is null) return StatusCode(503);
                    using var content = new StringContent(Html(fields), Encoding.UTF8, "text/html");
                    using var response = await printer.PostAsync("/render", content, token);
                    if (response.StatusCode != HttpStatusCode.OK) return StatusCode(503);
                    return File(await response.Content.ReadAsByteArrayAsync(token), "application/pdf", "parcel.pdf");
                }
                catch (HttpRequestException) { return StatusCode(503); }
                catch (TaskCanceledException) when (!token.IsCancellationRequested) { return StatusCode(503); }
        }
    }

    private static (string Key, string Label, string Value)[] Summary(FeatureCard card) =>
    [
        ("parcel_number", "Parcel or feature", card.Label),
        ("district", "District", card.District ?? ""),
        ("project", "Project", card.Project ?? ""),
        ("developer", "Developer", Attribute(card, "developer_name")),
        ("sheet_reference", "Sheet reference", Attribute(card, "ID_sheets")),
        ("layer", "Layer", card.LayerId),
        ("source_objectid", "Source OBJECTID", Attribute(card, "OBJECTID")),
        ("business_id", "Business ID", Attribute(card, "id"))
    ];

    private static string Attribute(FeatureCard card, string name) =>
        card.Attributes.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";

    private static string CsvCell(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormKC).TrimStart('\uFEFF');
        var significant = normalized.TrimStart();
        var spreadsheetCommand = normalized.StartsWith('\t') || normalized.StartsWith('\r') || normalized.StartsWith('\n')
            || significant.StartsWith('=') || significant.StartsWith('+') || significant.StartsWith('-') || significant.StartsWith('@');
        if (spreadsheetCommand) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string Html((string Key, string Label, string Value)[] fields)
    {
        var html = new StringBuilder("""
            <!doctype html><html lang="en"><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline';">
            <style>
            @page { size: A4; margin: 20mm; }
            body { margin:0; color:#142f25; font: 12pt 'Noto Sans','Noto Sans Arabic',sans-serif; }
            header { border-bottom:2px solid #315a47; padding:0 0 16px; margin-bottom:26px; }
            h1 { font-size:28pt; margin:6px 0 0; }
            table { border-collapse:collapse; width:100%; }
            th, td { padding:12px 10px; border-bottom:1px solid #cad6d0; vertical-align:top; overflow-wrap:anywhere; }
            th { width:29%; text-align:left; color:#315a47; font-size:10pt; }
            td { text-align:start; white-space:pre-wrap; unicode-bidi:isolate; }
            tr { break-inside:avoid; }
            </style></head><body><header>Hayyiz<h1>Parcel card</h1></header><table>
            """);
        foreach (var (_, label, value) in fields)
        {
            var rtl = value.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.OtherLetter
                && (c is >= '\u0600' and <= '\u08FF' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF'));
            html.Append("<tr><th scope=\"row\">").Append(HtmlEncoder.Default.Encode(label))
                .Append("</th><td dir=\"").Append(rtl ? "rtl" : "ltr").Append("\">")
                .Append(HtmlEncoder.Default.Encode(value.Length == 0 ? "—" : value)).Append("</td></tr>");
        }
        return html.Append("</table></body></html>").ToString();
    }
}
