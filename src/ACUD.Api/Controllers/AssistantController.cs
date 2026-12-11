using System.ComponentModel.DataAnnotations;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using ACUD.Api.Assistant.Exporting;
using ACUD.Api.Assistant.Layouts;
using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record AssistantQuestion(
    [StringLength(100)] string? Parcel,
    [Required, StringLength(2000)] string Question,
    Guid? FeatureId = null,
    [StringLength(8)] string? Lang = null,
    Guid? SessionId = null,
    [StringLength(64)] string? ActionOverride = null);

public sealed record AssistantKpi(
    string Key,
    string LabelEn,
    string LabelAr,
    string Value,
    string SubtextEn,
    string SubtextAr,
    string Accent);

public sealed record AssistantBreakdown(
    string LabelEn,
    string LabelAr,
    double Percent,
    int Count,
    string DetailEn,
    string DetailAr);

public sealed record AssistantSource(
    Guid FeatureId,
    long FeatureVersion,
    string Title,
    string? District,
    double AreaSqM,
    string Category,
    string Path);

public sealed record AssistantPdfRequest(
    [Required, StringLength(500)] string Title,
    [Required, StringLength(20000)] string Answer,
    [StringLength(8)] string? Lang = null,
    [StringLength(64)] string? Provider = null,
    AssistantKpi[]? Kpis = null,
    AssistantBreakdown[]? Breakdown = null,
    Dictionary<string, string>? Facts = null,
    AssistantSource[]? Sources = null);

[ApiController]
[Route("api/v1/assistant")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AssistantController(
    AccessCatalog access,
    ACUDDbContext db,
    AssistantOrchestrator orchestrator,
    ExportTokenManager exports,
    StreamingExcelExporter excelExporter,
    IHttpClientFactory clients,
    ILogger<AssistantController> logger) : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [HttpPost("ask")]
    public async Task<IActionResult> Ask([FromBody] AssistantQuestion input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();
        if (string.IsNullOrWhiteSpace(input.Question)) return BadRequest();

        try
        {
            var resp = await orchestrator.ExecuteAsync(
                new OrchestratorRequest(
                    actor,
                    input.Question.Trim(),
                    input.Parcel,
                    input.FeatureId,
                    input.SessionId,
                    input.Lang ?? "ar",
                    input.ActionOverride),
                token);

            var r = resp.Result;
            return Ok(new
            {
                sessionId = resp.SessionId,
                sessionTitle = resp.SessionTitle,
                status = r.Status,
                toolName = r.ToolName,
                mode = r.Mode,
                provider = resp.Provider,
                fastPath = resp.FastPath,
                promptTokens = resp.PromptTokens,
                completionTokens = resp.CompletionTokens,
                cachedTokens = resp.CachedTokens,
                estimatedCostUsd = resp.EstimatedCostUsd,
                latencyMs = resp.LatencyMs,
                verifierPassed = resp.VerifierPassed,
                answerEn = r.AnswerEn,
                answerAr = r.AnswerAr,
                kpis = r.Kpis,
                breakdown = r.Breakdown,
                facts = r.Facts,
                sources = r.Sources,
                highlightFeatureIds = r.HighlightFeatureIds,
                highlightExtent = r.HighlightExtent,
                highlightReasonEn = r.HighlightReasonEn,
                highlightReasonAr = r.HighlightReasonAr,
                exportToken = r.ExportToken,
                table = r.Table,
                documents = r.Documents,
                comparison = r.Comparison,
                history = r.History,
                qualityAudit = r.QualityAudit,
                layout = r.Layout,
                optimization = r.Optimization,
                followups = r.Followups,
                matches = r.Matches
            });
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
    }

    [HttpPost("ask/stream")]
    public async Task AskStream([FromBody] AssistantQuestion input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token))
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (string.IsNullOrWhiteSpace(input.Question))
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.Headers.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-store, no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        async Task EmitAsync(string eventName, object data)
        {
            if (HttpContext.RequestAborted.IsCancellationRequested) return;
            var json = JsonSerializer.Serialize(data, JsonOpts);
            await Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", Encoding.UTF8, HttpContext.RequestAborted);
            await Response.Body.FlushAsync(HttpContext.RequestAborted);
        }

        try
        {
            await orchestrator.StreamAsync(
                new OrchestratorRequest(
                    actor,
                    input.Question.Trim(),
                    input.Parcel,
                    input.FeatureId,
                    input.SessionId,
                    input.Lang ?? "ar",
                    input.ActionOverride),
                EmitAsync,
                HttpContext.RequestAborted);
        }
        catch (UnauthorizedAccessException)
        {
            await EmitAsync("error", new { code = 404, message = "Session not found" });
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation("Client cancelled SSE stream cleanly via Stop Generating.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error during assistant SSE stream.");
            await EmitAsync("error", new { code = 500, message = "Stream interrupted" });
        }
    }

    [HttpPost("map-features")]
    public async Task<IActionResult> MapFeatures([FromBody] Guid[] featureIds, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();
        if (featureIds.Length is < 1 or > 1000) return BadRequest();

        var geometry = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(jsonb_agg(jsonb_build_object(
                'featureId', p.feature_id, 'label', p.label, 'geometry', public.ST_AsGeoJSON(p.shape, 9)::jsonb
            )), '[]'::jsonb)::text AS "Value"
            FROM catalog.feature_read p JOIN gis.feature_registry r USING(feature_id)
            WHERE p.feature_id = ANY({featureIds}) AND p.layer_id='cp_parcel'
                AND NOT r.archived AND p.shape IS NOT NULL
                AND docs.feature_has_grant(p.feature_id, {actor}, 'View')
            """).SingleAsync(token);
        return Content(geometry, "application/json");
    }

    [HttpGet("export/{id:guid}/rows")]
    public async Task<IActionResult> ExportRows(
        Guid id,
        [FromQuery, Range(1, 100000)] int page = 1,
        [FromQuery, Range(1, 200)] int pageSize = 50,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortOrder = null,
        [FromQuery] string? q = null,
        CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();
        var data = await exports.ReadPageAsync(actor, id, page, pageSize, sortBy, sortOrder, q, token);
        return data is null ? NotFound() : Ok(data);
    }

    [HttpGet("export/{id:guid}")]
    public async Task<IActionResult> ExportFile(
        Guid id,
        [FromQuery] string format = "xlsx",
        [FromQuery] string orientation = "landscape",
        [FromQuery] string mode = "full",
        [FromQuery] string lang = "ar",
        CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();

        var tokenRow = await exports.LoadOwnedTokenAsync(id, actor, token);
        if (tokenRow is null) return NotFound();
        var arabic = !string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);

        if (string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase))
        {
            var pagePreview = await exports.ReadPageAsync(actor, id, 1, 1, null, null, null, token);
            // Open XML needs a seekable package. A temporary file keeps memory independent of the download size.
            var output = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            try
            {
                await excelExporter.WriteWorkbookAsync(
                    arabic ? "كشف أراضي ACUD" : "ACUD Parcels",
                    ExportTokenManager.ParcelColumns,
                    exports.StreamAllRowsAsync(actor, id, token),
                    pagePreview?.GrandTotals,
                    arabic,
                    output,
                    token);
                output.Position = 0;
                Response.Headers.ContentLanguage = arabic ? "ar" : "en";
                return File(output, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"acud-parcels-{id:N}.xlsx");
            }
            catch
            {
                await output.DisposeAsync();
                throw;
            }
        }

        if (!string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Use format=xlsx or format=pdf" });

        var printer = clients.CreateClient("parcel-pdf");
        if (printer.BaseAddress is null) return StatusCode(503);
        printer.Timeout = TimeSpan.FromSeconds(150);

        orientation = string.Equals(orientation, "landscape", StringComparison.OrdinalIgnoreCase) ? "landscape" : "portrait";
        var pageStats = await exports.ReadPageAsync(actor, id, 1, 1, null, null, null, token);
        await using var compressed = new MemoryStream();
        await using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            await WritePdfChunksAsync(gzip, exports.StreamAllRowsAsync(actor, id, token), pageStats?.GrandTotals, orientation, arabic, mode, token);
        compressed.Position = 0;
        using var renderReq = new StreamContent(compressed);
        renderReq.Headers.ContentType = new("application/json");
        renderReq.Headers.ContentEncoding.Add("gzip");
        using var renderMessage = new HttpRequestMessage(HttpMethod.Post, "/render-chunked") { Content = renderReq };
        using var renderRes = await printer.SendAsync(renderMessage, HttpCompletionOption.ResponseHeadersRead, token);
        if (!renderRes.IsSuccessStatusCode) return StatusCode(503);

        Response.Headers.ContentLanguage = arabic ? "ar" : "en";
        Response.Headers.ContentDisposition = $"attachment; filename=\"acud-export-{orientation}.pdf\"";
        Response.ContentType = "application/pdf";
        Response.ContentLength = renderRes.Content.Headers.ContentLength;
        await using var pdf = await renderRes.Content.ReadAsStreamAsync(token);
        await pdf.CopyToAsync(Response.Body, token);
        return new EmptyResult();
    }

    [HttpPost("export-pdf")]
    public async Task<IActionResult> ExportPdf([FromBody] AssistantPdfRequest input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();

        var printer = clients.CreateClient("parcel-pdf");
        if (printer.BaseAddress is null) return StatusCode(503);

        var arabic = string.Equals(input.Lang, "ar", StringComparison.OrdinalIgnoreCase);
        var enc = HtmlEncoder.Default;
        var chartSvg = input.Breakdown is { Length: > 0 }
            ? SvgChartBuilder.BuildBreakdownBarSvg(input.Breakdown, arabic)
            : string.Empty;

        var sb = new StringBuilder();
        sb.Append($$"""
            <!doctype html><html lang="{{(arabic ? "ar" : "en")}}" dir="{{(arabic ? "rtl" : "ltr")}}"><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; font-src data:;">
            <style>
            {{PdfFonts.CairoStyleRules}}
            @page { size: A4; margin: 16mm; }
            body { margin:0; color:#111215; font: 10.5pt/1.55 'Cairo','Noto Sans','Noto Sans Arabic',sans-serif; }
            header { border-bottom:3px solid #dc1f26; padding-bottom:10px; margin-bottom:16px; display:flex; justify-content:space-between; align-items:flex-end; }
            .brand { font-size:13pt; font-weight:800; color:#dc1f26; letter-spacing:-0.02em; }
            .meta { font-size:8.5pt; color:#64748b; }
            h1 { font-size:15pt; margin:4px 0 0; }
            .summary { background:#f8f9fb; border:1px solid #e2e6ee; border-radius:8px; padding:12px 14px; margin-bottom:14px; white-space:pre-wrap; }
            .kpis { display:table; width:100%; table-layout:fixed; border-spacing:8px 0; margin:0 -8px 14px; }
            .kpi { display:table-cell; border:1px solid #e2e6ee; border-top:3px solid #dc1f26; border-radius:6px; padding:9px 10px; vertical-align:top; }
            .kpi-label { font-size:8pt; color:#64748b; }
            .kpi-val { font-size:12pt; font-weight:800; margin:3px 0; }
            .kpi-sub { font-size:8pt; color:#64748b; }
            h2 { font-size:10.5pt; color:#dc1f26; margin:14px 0 6px; border-bottom:1px solid #e2e6ee; padding-bottom:3px; }
            table { width:100%; border-collapse:collapse; margin-bottom:12px; font-size:9.2pt; }
            th, td { border-bottom:1px solid #e2e6ee; padding:6px 8px; text-align:start; }
            th { color:#475569; font-weight:700; width:34%; }
            </style></head><body>
            <header><div><div class="brand">ACUD — {{enc.Encode(arabic ? "التقرير التنفيذي للمساعد الذكي" : "AI Executive GIS Report")}}</div><h1>{{enc.Encode(input.Title)}}</h1></div>
            <div class="meta" dir="ltr">{{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}} UTC{{(string.IsNullOrWhiteSpace(input.Provider) ? "" : " · " + enc.Encode(input.Provider))}}</div></header>
            <div class="summary">{{enc.Encode(input.Answer.Replace("**", ""))}}</div>
            """);

        if (input.Kpis is { Length: > 0 })
        {
            sb.Append("""<div class="kpis">""");
            foreach (var kpi in input.Kpis)
            {
                var label = arabic ? kpi.LabelAr : kpi.LabelEn;
                var sub = arabic ? kpi.SubtextAr : kpi.SubtextEn;
                sb.Append($"""<div class="kpi"><div class="kpi-label">{enc.Encode(label)}</div><div class="kpi-val" dir="ltr">{enc.Encode(kpi.Value)}</div><div class="kpi-sub">{enc.Encode(sub)}</div></div>""");
            }
            sb.Append("</div>");
        }

        if (!string.IsNullOrWhiteSpace(chartSvg))
        {
            sb.Append($"<h2>{enc.Encode(arabic ? "التمثيل البياني المتجه" : "Vector Breakdown Chart")}</h2>{chartSvg}");
        }

        if (input.Facts is { Count: > 0 })
        {
            sb.Append($"<h2>{enc.Encode(arabic ? "بيانات وخصائص القطعة" : "Parcel Attributes & Facts")}</h2><table><tbody>");
            foreach (var pair in input.Facts)
                sb.Append($"<tr><th>{enc.Encode(pair.Key)}</th><td>{enc.Encode(pair.Value)}</td></tr>");
            sb.Append("</tbody></table>");
        }

        if (input.Breakdown is { Length: > 0 })
        {
            sb.Append($"<h2>{enc.Encode(arabic ? "التوزيع التفصيلي" : "Breakdown Summary")}</h2><table><tbody>");
            foreach (var row in input.Breakdown)
            {
                var label = arabic ? row.LabelAr : row.LabelEn;
                var detail = arabic ? row.DetailAr : row.DetailEn;
                sb.Append($"<tr><th>{enc.Encode(label)}</th><td dir=\"ltr\">{row.Percent:0.#}% ({enc.Encode(detail)})</td></tr>");
            }
            sb.Append("</tbody></table>");
        }

        if (input.Sources is { Length: > 0 })
        {
            sb.Append($"<h2>{enc.Encode(arabic ? "القطع المرجعية المستشهد بها" : "Cited Parcels")}</h2><table><thead><tr>");
            sb.Append($"<th>{enc.Encode(arabic ? "كود القطعة" : "Parcel")}</th><th>{enc.Encode(arabic ? "الحي" : "District")}</th><th>{enc.Encode(arabic ? "المساحة (م²)" : "Area (m²)")}</th><th>{enc.Encode(arabic ? "الإصدار" : "Version")}</th></tr></thead><tbody>");
            foreach (var src in input.Sources)
                sb.Append($"<tr><td dir=\"ltr\">{enc.Encode(src.Title)}</td><td>{enc.Encode(src.District ?? "—")}</td><td dir=\"ltr\">{src.AreaSqM:N0} m²</td><td dir=\"ltr\">v{src.FeatureVersion}</td></tr>");
            sb.Append("</tbody></table>");
        }

        sb.Append("</body></html>");

        try
        {
            using var content = new StringContent(sb.ToString(), Encoding.UTF8, "text/html");
            using var response = await printer.PostAsync("/render", content, token);
            if (response.StatusCode != HttpStatusCode.OK) return StatusCode(503);
            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            Response.Headers.ContentLanguage = arabic ? "ar" : "en";
            Response.Headers.ContentDisposition = "attachment; filename=\"acud-assistant-report.pdf\"";
            return File(bytes, "application/pdf", "acud-assistant-report.pdf");
        }
        catch (HttpRequestException) { return StatusCode(503); }
        catch (TaskCanceledException) when (!token.IsCancellationRequested) { return StatusCode(503); }
    }

    private static readonly HtmlEncoder PdfTableEncoder = HtmlEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Arabic);

    private static async Task WritePdfChunksAsync(
        Stream destination,
        IAsyncEnumerable<Dictionary<string, object?>> rows,
        Dictionary<string, object?>? grandTotals,
        string orientation,
        bool arabic,
        string mode,
        CancellationToken token)
    {
        var summary = string.Equals(mode, "summary", StringComparison.OrdinalIgnoreCase);
        var rowsPerChunk = summary ? 60 : 300;
        var totalRows = Convert.ToInt64(grandTotals?.GetValueOrDefault("totalRows") ?? 0L);
        var sectionCount = summary ? 1 : Math.Max(1, (long)Math.Ceiling((double)totalRows / rowsPerChunk));
        var batch = new List<Dictionary<string, object?>>(rowsPerChunk);
        using var json = new Utf8JsonWriter(destination, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        json.WriteStartObject();
        json.WriteStartArray("chunks");
        var sheet = 1;
        await foreach (var row in rows.WithCancellation(token))
        {
            batch.Add(row);
            if (batch.Count < rowsPerChunk) continue;
            json.WriteStringValue(BuildPdfChunk(batch, grandTotals, orientation, arabic, mode, sheet++, sectionCount));
            await json.FlushAsync(token);
            batch.Clear();
            if (summary) break;
        }
        if (batch.Count > 0 || sheet == 1)
            json.WriteStringValue(BuildPdfChunk(batch, grandTotals, orientation, arabic, mode, sheet, sectionCount));
        json.WriteEndArray();
        json.WriteEndObject();
        await json.FlushAsync(token);
    }

    private static string BuildPdfChunk(
        List<Dictionary<string, object?>> rows, Dictionary<string, object?>? grandTotals,
        string orientation, bool arabic, string mode, int sheet, long sectionCount)
    {
        var enc = PdfTableEncoder;
        var pageRule = orientation == "landscape" ? "A4 landscape" : "A4 portrait";
        var totalRows = grandTotals?.GetValueOrDefault("totalRows")?.ToString() ?? rows.Count.ToString();
        var totalAreaM2 = grandTotals?.GetValueOrDefault("areaSqM") is double m2 ? $"{m2:N2} m²" : "—";
        var totalFeddan = grandTotals?.GetValueOrDefault("areaFeddan") is double f ? $"{f:0.####} Feddan" : "—";

        var sb = new StringBuilder();
        sb.Append($$"""
            <!doctype html><html lang="{{(arabic ? "ar" : "en")}}" dir="{{(arabic ? "rtl" : "ltr")}}"><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; font-src data:;">
            <style>
            {{PdfFonts.CairoStyleRules}}
            @page { size: {{pageRule}}; margin: 12mm; }
            body { margin:0; font: 8.5pt/1.4 'Cairo','Noto Sans','Noto Sans Arabic',sans-serif; color:#0f172a; }
            header { display:flex; justify-content:space-between; border-bottom:2.5px solid #dc1f26; padding-bottom:6px; margin-bottom:10px; }
            .totals { background:#f8fafc; border:1px solid #cbd5e1; border-radius:6px; padding:6px 10px; margin-bottom:8px; font-weight:700; }
            table { width:100%; border-collapse:collapse; font-size:8pt; }
            th, td { border-bottom:1px solid #e2e8f0; padding:4px 6px; text-align:start; }
            th { background:#0f172a; color:#fff; }
            </style></head><body>
            <header><strong style="color:#dc1f26">ACUD — {{enc.Encode(arabic ? "كشف محفظة الأراضي الرسمي" : "ACUD Official Portfolio Table")}} ({{sheet}}/{{sectionCount}})</strong>
            <span dir="ltr">{{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}} UTC · {{enc.Encode(mode)}}</span></header>
            """);
        if (sheet == 1)
        {
            sb.Append($"""<div class="totals">{enc.Encode(arabic ? "الإجمالي:" : "Grand Totals:")} {totalRows} {enc.Encode(arabic ? "قطعة" : "parcels")} · <span dir="ltr">{totalAreaM2}</span> · <span dir="ltr">{totalFeddan}</span></div>""");
        }
        sb.Append("<table><thead><tr>");
        foreach (var col in ExportTokenManager.ParcelColumns)
            sb.Append($"<th>{enc.Encode(arabic ? col.LabelAr : col.LabelEn)}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            sb.Append("<tr>");
            foreach (var col in ExportTokenManager.ParcelColumns)
            {
                row.TryGetValue(col.Key, out var val);
                var dirAttr = col.Numeric || col.Key == "parcelNumber" ? " dir=\"ltr\"" : "";
                sb.Append($"<td{dirAttr}>{enc.Encode(Convert.ToString(val, System.Globalization.CultureInfo.InvariantCulture) ?? "—")}</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></body></html>");
        return sb.ToString();
    }

    private Task<bool> CanUseAssistantAsync(Guid actor, CancellationToken token) => access.AllowsAssistantAsync(actor, token);
}
