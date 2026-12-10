using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record AssistantQuestion(
    [StringLength(100)] string? Parcel,
    [Required, StringLength(2000)] string Question,
    Guid? FeatureId = null,
    [StringLength(8)] string? Lang = null);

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
public sealed partial class AssistantController(
    ACUDDbContext database,
    ParcelReads parcels,
    AccessCatalog access,
    IConfiguration config,
    IHttpClientFactory clients,
    ILogger<AssistantController> logger) : ControllerBase
{
    private static readonly string[] Fields =
    [
        "parcel_number", "district_name", "project_name", "developer_name",
        "landuse_type_id", "specific_landuse_id", "status_id", "allocationd_date", "total_area", "net_area"
    ];

    [HttpPost("ask")]
    public async Task<IActionResult> Ask(AssistantQuestion input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        var hasAllowedRole = await database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM auth.user_roles ur
                JOIN auth.roles r ON r."Id" = ur."RoleId"
                WHERE ur."UserId" = {actor}
                  AND r."Name" IN ('Administrative Officer', 'Board Member', 'Planning Sector Engineer', 'GIS Editor', 'GIS Reviewer')
            ) AS "Value"
            """).SingleAsync(token);
        var grants = await access.ListAsync(actor, token);
        if (!hasAllowedRole && !grants.Any(grant => grant.Action == nameof(AccessAction.UseAssistant)))
            return Forbid();
        if (!grants.Any(grant => grant.Action == nameof(AccessAction.UseAssistant)))
            return Forbid();

        var question = input.Question.Trim();
        if (question.Length == 0) return BadRequest();

        var allowedLayers = config.GetSection("ACUD:Assistant:Layers").Get<string[]>() ?? ["cp_parcel"];
        var explicitParcel = input.Parcel?.Trim() ?? "";
        var detectedToken = explicitParcel.Length > 0 ? explicitParcel : ExtractParcelHint(question);

        if (input.FeatureId is Guid requestedFeature)
        {
            if (await access.AllowsScopedFeatureAsync(actor, requestedFeature, AccessAction.UseAssistant, token))
                return await BuildParcelResponseAsync(actor, requestedFeature, question, token);
            return Ok(new { status = "NoEvidence" });
        }

        if (detectedToken.Length > 0)
        {
            var matches = (await parcels.SearchAsync(actor, detectedToken, 1, 20, token)).Items;
            var visible = new List<FeatureSummary>();
            foreach (var match in matches)
            {
                if (allowedLayers.Contains(match.LayerId, StringComparer.Ordinal)
                    && await access.AllowsScopedFeatureAsync(actor, match.FeatureId, AccessAction.UseAssistant, token))
                    visible.Add(match);
            }
            if (visible.Count == 1)
                return await BuildParcelResponseAsync(actor, visible[0].FeatureId, question, token);
            if (visible.Count > 1)
            {
                var exact = visible.Where(v => string.Equals(v.Label, detectedToken, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count == 1)
                    return await BuildParcelResponseAsync(actor, exact[0].FeatureId, question, token);
                if (explicitParcel.Length > 0)
                    return Ok(new { status = "ChooseParcel", matches = visible });
            }
        }

        return await BuildPortfolioResponseAsync(actor, question, token);
    }

    private async Task<IActionResult> BuildParcelResponseAsync(Guid actor, Guid featureId, string question, CancellationToken token)
    {
        var card = await parcels.CardAsync(actor, featureId, export: false, token);
        if (card is null) return NotFound();
        var domains = await parcels.DomainsAsync(actor, card.LayerId, token);
        var domainLookup = domains.ToDictionary(d => $"{d.Domain}:{d.Code}", d => d.Label);
        var docs = await database.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM docs.feature_documents fd
            JOIN docs.documents d USING (document_id)
            WHERE fd.feature_id = {featureId} AND docs.can_open_feature_version(fd.feature_id, d.document_id, d.last_version, {actor})
            """).SingleAsync(token);
        var history = await parcels.HistoryAsync(actor, featureId, 1, 10, token);

        var facts = new Dictionary<string, string>();
        foreach (var field in Fields)
        {
            if (!card.Attributes.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null) continue;
            var raw = value.ToString();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (field == "landuse_type_id" && int.TryParse(raw, out var pCode) && domainLookup.TryGetValue($"primary_use:{pCode}", out var pLabel))
                facts[field] = $"{pLabel} ({raw})";
            else if (field == "specific_landuse_id" && int.TryParse(raw, out var sCode) && domainLookup.TryGetValue($"secondary_use:{sCode}", out var sLabel))
                facts[field] = $"{sLabel} ({raw})";
            else
                facts[field] = raw;
        }

        var areaSqM = card.Attributes.TryGetProperty("total_area", out var totalProp) && totalProp.ValueKind == JsonValueKind.Number
            ? totalProp.GetDouble() : 0;
        var useText = facts.GetValueOrDefault("landuse_type_id") ?? "—";
        var devText = facts.GetValueOrDefault("developer_name") ?? "—";

        var kpis = new[]
        {
            new AssistantKpi("area", "Parcel Area", "مساحة القطعة", $"{areaSqM:N0} m²",
                $"CRS EPSG:{card.Srid}", $"نظام EPSG:{card.Srid}", "red"),
            new AssistantKpi("version", "Approved Version", "الإصدار المعتمد", $"v{card.Version}",
                $"{history.Count} history record(s)", $"{history.Count} سجل تاريخي", "ink"),
            new AssistantKpi("attachments", "Attached Documents", "المستندات المرفقة", $"{docs} docs",
                devText, devText, "amber")
        };

        var breakdown = new[]
        {
            new AssistantBreakdown("Parcel Documentation Coverage", "اكتمال الملف والمستندات",
                docs > 0 ? 100 : 35, docs,
                $"{docs} verified document(s) attached", $"{docs} مستند(ات) مرفقة"),
            new AssistantBreakdown("Approved Audit History", "سجل الاعتمادات التاريخي",
                history.Count > 0 ? 100 : 25, history.Count,
                $"{history.Count} recorded change(s)", $"{history.Count} سجل(ات) تاريخية")
        };

        var answerEn = $"Parcel **{card.Label}** ({card.District ?? "Unspecified district"}) covers **{areaSqM:N0} m²** under land use **{useText}**. Current approved version is **v{card.Version}** with **{docs} attached document(s)** and **{history.Count} recorded history entries**.";
        var answerAr = $"القطعة **{card.Label}** ({card.District ?? "حي غير محدد"}) بمساحة **{areaSqM:N0} م²** واستخدام **{useText}**. الإصدار المعتمد الحالي **v{card.Version}** وتضم **{docs} مستند(ات)** و**{history.Count} سجل(ات) معتمدة**.";

        var llmText = await TryExternalLlmAsync(question, new { mode = "parcel", card.Label, card.District, card.Project, card.Version, facts, docs, history = history.Count }, token);
        if (!string.IsNullOrWhiteSpace(llmText))
        {
            answerEn = llmText;
            answerAr = llmText;
        }

        return Ok(new
        {
            status = "Answered",
            mode = "parcel",
            provider = string.IsNullOrWhiteSpace(llmText) ? "acud-db" : (config["ACUD:Assistant:Provider"] ?? "llm"),
            answerEn,
            answerAr,
            kpis,
            breakdown,
            facts,
            sources = new[]
            {
                new AssistantSource(card.FeatureId, card.Version, card.Label, card.District, areaSqM, "parcel", $"/api/v1/features/{card.FeatureId}")
            }
        });
    }

    private async Task<IActionResult> BuildPortfolioResponseAsync(Guid actor, string question, CancellationToken token)
    {
        var portfolioJson = await database.Database.SqlQuery<string>($"""
            SELECT gis.assistant_portfolio_summary({actor}) AS "Value"
            """).SingleAsync(token);

        using var doc = JsonDocument.Parse(portfolioJson);
        var root = doc.RootElement;
        var total = root.GetProperty("totalCount").GetInt32();
        var totalArea = root.GetProperty("totalArea").GetDouble();
        var transacted = root.GetProperty("transactedCount").GetInt32();
        var transactedArea = root.GetProperty("transactedArea").GetDouble();
        var untransacted = root.GetProperty("untransactedCount").GetInt32();
        var utility = root.GetProperty("utilityCount").GetInt32();
        var approvedReviews = root.GetProperty("approvedReviews").GetInt32();
        var pendingReviews = root.GetProperty("pendingReviews").GetInt32();
        var transactedPct = total > 0 ? Math.Round(transacted * 100.0 / total, 1) : 0;
        var untransactedPct = total > 0 ? Math.Round(untransacted * 100.0 / total, 1) : 0;
        var utilityPct = total > 0 ? Math.Round(utility * 100.0 / total, 1) : 0;

        var kpis = new[]
        {
            new AssistantKpi("total_area", "Total Scoped Area", "إجمالي المساحة المتاحة",
                $"{totalArea:N0} m²", $"{total} active parcels", $"{total} قطعة نشطة", "red"),
            new AssistantKpi("transacted", "Transacted Lands", "الأراضي المتعامل عليها",
                $"{transactedPct:0.#}% ({transacted})", $"{transactedArea:N0} m² allocated", $"{transactedArea:N0} م² مخصصة", "ink"),
            new AssistantKpi("utilities", "Service & Utility Lands", "أراضي الخدمات والمرافق",
                $"{utility} parcels", $"{untransacted} untransacted · {pendingReviews} pending review",
                $"{untransacted} غير متعامل عليها · {pendingReviews} بانتظار المراجعة", "amber")
        };

        var breakdown = new List<AssistantBreakdown>
        {
            new("Transacted / Allocated Lands", "الأراضي المتعامل عليها", transactedPct, transacted,
                $"{transacted} of {total} parcels", $"{transacted} من {total} قطعة"),
            new("Untransacted / Available Lands", "الأراضي غير المتعامل عليها", untransactedPct, untransacted,
                $"{untransacted} of {total} parcels", $"{untransacted} من {total} قطعة"),
            new("Service & Utility Lands", "أراضي الخدمات والمرافق", utilityPct, utility,
                $"{utility} of {total} parcels", $"{utility} من {total} قطعة")
        };

        foreach (var d in root.GetProperty("districts").EnumerateArray())
        {
            var dName = d.GetProperty("district").GetString() ?? "District";
            var dTotal = d.GetProperty("total").GetInt32();
            var dTrans = d.GetProperty("transacted").GetInt32();
            var pct = dTotal > 0 ? Math.Round(dTrans * 100.0 / dTotal, 1) : 0;
            breakdown.Add(new AssistantBreakdown(dName, dName, pct, dTotal,
                $"{dTrans}/{dTotal} transacted", $"{dTrans}/{dTotal} متعامل عليها"));
        }

        var sources = root.GetProperty("samples").EnumerateArray().Select(s => new AssistantSource(
            s.GetProperty("featureId").GetGuid(),
            s.GetProperty("version").GetInt64(),
            s.GetProperty("label").GetString() ?? "Parcel",
            s.GetProperty("district").GetString(),
            s.GetProperty("areaSqM").GetDouble(),
            s.GetProperty("category").GetString() ?? "transacted",
            $"/api/v1/features/{s.GetProperty("featureId").GetGuid()}"
        )).ToArray();

        var answerEn = $"Based on your authorized GIS records: **{total} active parcels** spanning **{totalArea:N0} m²** — **{transacted} Transacted ({transactedPct:0.#}%)**, **{untransacted} Untransacted ({untransactedPct:0.#}%)**, and **{utility} Service & Utility parcels ({utilityPct:0.#}%)**. There are **{approvedReviews} approved** and **{pendingReviews} pending** spatial change requests.";
        var answerAr = $"وفقًا لسجلات نظم المعلومات الجغرافية المصرح بها لك: إجمالي **{total} قطعة نشطة** بمساحة **{totalArea:N0} م²** — منها **{transacted} متعامل عليها ({transactedPct:0.#}%)**، و**{untransacted} غير متعامل عليها ({untransactedPct:0.#}%)**، و**{utility} أراضي خدمات ومرافق ({utilityPct:0.#}%)**. يوجد **{approvedReviews} طلبًا معتمدًا** و**{pendingReviews} طلبًا بانتظار المراجعة**.";

        var llmText = await TryExternalLlmAsync(question, JsonSerializer.Deserialize<JsonElement>(portfolioJson), token);
        if (!string.IsNullOrWhiteSpace(llmText))
        {
            answerEn = llmText;
            answerAr = llmText;
        }

        return Ok(new
        {
            status = "Answered",
            mode = "portfolio",
            provider = string.IsNullOrWhiteSpace(llmText) ? "acud-db" : (config["ACUD:Assistant:Provider"] ?? "llm"),
            answerEn,
            answerAr,
            kpis,
            breakdown,
            sources
        });
    }

    private async Task<string?> TryExternalLlmAsync(string question, object contextData, CancellationToken token)
    {
        var apiKey = config["ACUD:Assistant:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        var provider = (config["ACUD:Assistant:Provider"] ?? "OpenAI").Trim().ToLowerInvariant();
        var model = config["ACUD:Assistant:Model"] ?? (provider == "gemini" ? "gemini-2.5-flash" : "gpt-4o-mini");
        var apiUrl = config["ACUD:Assistant:ApiUrl"];
        var systemPrompt = "You are the ACUD Enterprise GIS Executive Assistant. Answer concisely using ONLY the verified JSON facts supplied. Never invent numbers or parcel IDs. Respond in the same language as the user's question (Arabic or English).";
        var userPayload = $"Question: {question}\n\nVerified GIS Database Context:\n{JsonSerializer.Serialize(contextData)}";

        try
        {
            using var client = clients.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(12);
            if (provider == "gemini")
            {
                var endpoint = string.IsNullOrWhiteSpace(apiUrl)
                    ? $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}"
                    : apiUrl;
                var body = JsonSerializer.Serialize(new
                {
                    systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                    contents = new[] { new { parts = new[] { new { text = userPayload } } } }
                });
                using var response = await client.PostAsync(endpoint, new StringContent(body, Encoding.UTF8, "application/json"), token);
                if (!response.IsSuccessStatusCode) return null;
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
                return json.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
            }

            var url = string.IsNullOrWhiteSpace(apiUrl) ? "https://api.openai.com/v1/chat/completions" : apiUrl;
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            req.Content = new StringContent(JsonSerializer.Serialize(new
            {
                model,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPayload }
                },
                temperature = 0.2
            }), Encoding.UTF8, "application/json");
            using var res = await client.SendAsync(req, token);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(token), cancellationToken: token);
            return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            logger.LogWarning(ex, "Configured external LLM call failed; falling back to built-in database summary.");
            return null;
        }
    }

    [HttpPost("export-pdf")]
    public async Task<IActionResult> ExportPdf(AssistantPdfRequest input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        var grants = await access.ListAsync(actor, token);
        if (!grants.Any(g => g.Action == nameof(AccessAction.UseAssistant)))
            return Forbid();

        var printer = clients.CreateClient("parcel-pdf");
        if (printer.BaseAddress is null) return StatusCode(503);

        var arabic = string.Equals(input.Lang, "ar", StringComparison.OrdinalIgnoreCase);
        var enc = HtmlEncoder.Default;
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
            <div class="meta" dir="ltr">{{DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm")}} UTC{{(string.IsNullOrWhiteSpace(input.Provider) ? "" : " · " + enc.Encode(input.Provider))}}</div></header>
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

    private static string ExtractParcelHint(string question)
    {
        var match = ParcelPattern().Match(question);
        return match.Success ? match.Value : "";
    }

    [GeneratedRegex(@"\b(?:NAC-[A-Z0-9]+-\d{1,3}|R[78]-[A-Z0-9-]+|CBD-[A-Z0-9-]+|CITY-[AB]-\d{1,2}|MU[\s-]?\d{1,3}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParcelPattern();
}
