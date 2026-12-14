using System.Text.Json;
using ACUD.Api.Assistant.Layouts;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #4: Generates standard vector cartographic layouts or overlays saved official templates
/// using ST_AsSVG (EPSG:22992) + background mask rects (Zero AI Image Generation).
/// </summary>
public sealed class GenerateParcelLayoutTool(ACUDDbContext db, SvgMapBuilder mapBuilder) : IAssistantTool
{
    public string Name => "generate_parcel_layout";
    public string Description => "Generate calibrated SVG/PDF layouts for parcels, districts, or the authorized portfolio in EPSG:22992.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var parcelId = (GetString(args, "parcel_id") ?? string.Empty).Trim();
        var requestedIds = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("feature_ids", out var ids)
            && ids.ValueKind == JsonValueKind.Array ? ids.Deserialize<Guid[]>() : null;
        var cleanAudit = parcelId.Equals("audit:clean", StringComparison.OrdinalIgnoreCase);
        var flaggedAudit = parcelId.Equals("audit:flagged", StringComparison.OrdinalIgnoreCase);
        if (cleanAudit || flaggedAudit)
        {
            requestedIds = (cleanAudit ? context.AuditCleanIds : context.AuditFlaggedIds
                ?? (context.LastToolName == "run_data_quality_audit" ? context.ActiveFeatureIds.ToArray() : null)) ?? [];
            parcelId = "";
        }
        if (parcelId.Equals("previous_results", StringComparison.OrdinalIgnoreCase))
        {
            requestedIds = context.ActiveFeatureIds.ToArray();
            parcelId = "";
        }
        if (requestedIds is null && parcelId.Length == 0 && context.ActiveScopeLabel is not null)
            requestedIds = context.ActiveFeatureIds.ToArray();
        if (requestedIds is null && parcelId.Length == 0)
            parcelId = context.ActiveLayoutTarget ?? context.ActiveParcelLabel ?? string.Empty;
        var scopeLabel = cleanAudit
            ? (context.Language == "ar" ? $"تدقيق الجودة — {requestedIds!.Length} قطعة سليمة"
                : $"Data Quality Audit — {requestedIds!.Length} clean parcels")
            : requestedIds is not null && (flaggedAudit || context.LastToolName == "run_data_quality_audit")
            ? (context.Language == "ar" ? $"تدقيق الجودة — {requestedIds.Length} قطعة بها نواقص"
                : $"Data Quality Audit — {requestedIds.Length} flagged parcels")
            : GetString(args, "scope_label") ?? context.ActiveScopeLabel
                ?? (context.Language == "ar" ? "القطع المحددة" : "Selected parcels");

        var templateName = GetString(args, "template_name")?.Trim();
        var orientationHint = context.RawQuestion is { Length: > 0 } q
            && (q.Contains("portrait", StringComparison.OrdinalIgnoreCase) || q.Contains("طولي") || q.Contains("رأسي"))
            ? "portrait"
            : "landscape";

        if (requestedIds is { Length: 0 } || (requestedIds is null && parcelId.Length == 0))
        {
            return new ToolExecutionResult
            {
                Status = "NoEvidence",
                ToolName = Name,
                Mode = "layout",
                SummaryFacts = new { error = "missing_parcel_id" },
                AnswerEn = requestedIds is not null ? "The previous result has no parcels to draw." : "Specify a parcel code (e.g., NAC-A-01) before generating a layout sheet.",
                AnswerAr = requestedIds is not null ? "النتيجة السابقة لا تحتوي على قطع لرسمها." : "يرجى تحديد رقم القطعة (مثل NAC-A-01) لتوليد اللوحة الهندسية."
            };
        }

        var parcelSvg = requestedIds is null ? await mapBuilder.LoadLayoutAsync(actor, parcelId, token)
            : await mapBuilder.LoadLayoutForFeaturesAsync(actor, requestedIds, scopeLabel, token);
        var byArea = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("by_area", out var basis) && basis.ValueKind == JsonValueKind.True;
        if (parcelSvg is null)
        {
            return new ToolExecutionResult
            {
                Status = "NotRegistered",
                ToolName = Name,
                Mode = "layout",
                SummaryFacts = new { parcelId, found = false },
                AnswerEn = $"Not registered in ACUD database: no authorized parcel matches \"{parcelId}\".",
                AnswerAr = $"غير مسجل في قاعدة بيانات ACUD: لم يتم العثور على قطعة مصرح بها برقم \"{parcelId}\"."
            };
        }

        LayoutTemplateEntity? template = null;
        if (!string.IsNullOrWhiteSpace(templateName))
        {
            template = await db.LayoutTemplates
                .AsNoTracking()
                .Where(t => t.IsActive && (t.Name == templateName || EF.Functions.ILike(t.Name, "%" + templateName + "%")))
                .OrderByDescending(t => t.CreatedAt)
                .FirstOrDefaultAsync(token);
        }

        string svgMarkup;
        int wPx;
        int hPx;
        string effOrientation;
        string effectiveTemplateName;
        string mode;

        if (template is not null && template.Name != StandardLayoutRenderer.RegisteredName)
        {
            mode = "template";
            effOrientation = template.Orientation;
            wPx = template.WidthPx;
            hPx = template.HeightPx;
            effectiveTemplateName = template.Name;
            svgMarkup = TemplateOverlayRenderer.RenderCompositeSvg(template, parcelSvg, embedInlineBase64: true, imageEndpointUrl: null);
        }
        else
        {
            mode = "standard";
            effOrientation = template?.Orientation ?? orientationHint;
            effectiveTemplateName = StandardLayoutRenderer.RegisteredName;
            (svgMarkup, wPx, hPx) = StandardLayoutRenderer.BuildSvg(parcelSvg, effOrientation, context.Language == "ar", byArea);
        }

        if (requestedIds is not null)
            parcelId = await mapBuilder.SaveSelectionAsync(actor, requestedIds.Distinct().ToArray(), scopeLabel, token);
        var tplParam = template is not null ? $"&templateId={template.TemplateId}" : $"&orientation={effOrientation}";
        var pdfUrl = $"/api/v1/layouts/templates/render-parcel?parcelId={Uri.EscapeDataString(parcelId)}{tplParam}&basis={(byArea ? "area" : "count")}&format=pdf&lang={context.Language}";
        var svgUrl = $"/api/v1/layouts/templates/render-parcel?parcelId={Uri.EscapeDataString(parcelId)}{tplParam}&basis={(byArea ? "area" : "count")}&format=svg&lang={context.Language}";

        var layoutResult = new AssistantLayoutResult(
            template?.TemplateId,
            effectiveTemplateName,
            parcelSvg.ParcelNumber,
            parcelSvg.FeatureId,
            effOrientation,
            wPx,
            hPx,
            mode,
            svgMarkup,
            template is not null ? $"/api/v1/layouts/templates/{template.TemplateId}/background" : null,
            template?.SlotsJson,
            pdfUrl,
            svgUrl);

        var fullPortfolio = parcelId.Equals("portfolio:all", StringComparison.OrdinalIgnoreCase);
        var scopeEn = fullPortfolio ? "the full authorized portfolio" : requestedIds is not null ? scopeLabel : parcelSvg.District ?? parcelSvg.ParcelNumber;
        var scopeAr = fullPortfolio ? "كل الأراضي المتاحة لك" : requestedIds is not null ? scopeLabel : parcelSvg.District ?? parcelSvg.ParcelNumber;
        var arabic = context.Language == "ar";
        var opposite = effOrientation == "portrait" ? "landscape" : "portrait";
        var oppositeAr = opposite == "portrait" ? "طولية" : "أفقية";
        var changeOrientation = new AssistantSuggestedAction("Switch orientation", "تبديل اتجاه اللوحة",
            arabic ? $"اعمل اللوحة الهندسية الحالية {oppositeAr}" : $"Generate the current layout in {opposite}", Name);
        var answerEn = parcelSvg.IsGroup ? $"Generated the layout for **{scopeEn}** using **{parcelSvg.ClassifiedParcels?.Length}** authorized parcels and shares by {(byArea ? "area" : "count")}." : template is not null
            ? $"Generated template-overlaid sheet for parcel **{parcelSvg.ParcelNumber}** ({parcelSvg.AreaSqM:N2} m² / {parcelSvg.AreaFeddan:0.####} Feddan) using official template **{template.Name}** with mask background coverage."
            : $"Generated standard vector cartographic layout ({effOrientation}) for parcel **{parcelSvg.ParcelNumber}** ({parcelSvg.AreaSqM:N2} m² / {parcelSvg.AreaFeddan:0.####} Feddan) in EPSG:22992.";

        var answerAr = parcelSvg.IsGroup ? $"اتعملت لوحة **{scopeAr}** من **{parcelSvg.ClassifiedParcels?.Length}** قطعة متاحة، والنسب حسب {(byArea ? "المساحة" : "عدد القطع")}." : template is not null
            ? $"تم إسقاط بيانات وخريطة القطعة **{parcelSvg.ParcelNumber}** ({parcelSvg.AreaSqM:N2} م² / {parcelSvg.AreaFeddan:0.####} فدان) فوق القالب المعتمد **{template.Name}** مع تفعيل التغطية اللونية للنصوص السابقة."
            : $"تم توليد اللوحة الهندسية ({(effOrientation == "landscape" ? "عرضية" : "طولية")}) للقطعة **{parcelSvg.ParcelNumber}** بمساحة **{parcelSvg.AreaSqM:N2} م²** ({parcelSvg.AreaFeddan:0.####} فدان) بنظام الإحداثيات EPSG:22992.";

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "layout",
            SummaryFacts = new
            {
                parcelSvg.FeatureId,
                parcelSvg.ParcelNumber,
                parcelSvg.AreaSqM,
                parcelSvg.AreaFeddan,
                template = effectiveTemplateName,
                mode,
                orientation = effOrientation
            },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis =
            [
                new("layout_parcel", "Target Parcel", "القطعة", parcelSvg.ParcelNumber, parcelSvg.District ?? "—", parcelSvg.District ?? "—", "red"),
                new("layout_area", "Exact Vector Area", "المساحة القياسية", $"{parcelSvg.AreaSqM:N2} m²", $"{parcelSvg.AreaFeddan:0.####} Feddan", $"{parcelSvg.AreaFeddan:0.####} فدان", "ink"),
                new("layout_mode", "Render Mode", "وضع التوليد", mode == "template" ? "Template Overlay" : "Vector Standard", effOrientation, effOrientation, "amber")
            ],
            Sources = [new AssistantSource(parcelSvg.FeatureId, 1, parcelSvg.ParcelNumber, parcelSvg.District, parcelSvg.AreaSqM, "parcel", $"/api/v1/features/{parcelSvg.FeatureId}")],
            HighlightFeatureIds = parcelSvg.ClassifiedParcels?.Select(piece => piece.FeatureId).ToArray() ?? [parcelSvg.FeatureId],
            HighlightReasonEn = $"Layout sheet generated for {parcelSvg.ParcelNumber}",
            HighlightReasonAr = $"تم توليد لوحة للقطعة {parcelSvg.ParcelNumber}",
            Layout = layoutResult,
            Followups = parcelSvg.IsGroup ? [changeOrientation] :
                [changeOrientation,
                    new("Open parcel documents", "استعراض مستندات القطعة", arabic ? $"اعرض مستندات {parcelSvg.ParcelNumber}" : $"Show documents for {parcelSvg.ParcelNumber}", "search_documents"),
                    new("Executive brief PDF", "موجز تنفيذي للقطعة", arabic ? $"اعمِل موجز تنفيذي للقطعة {parcelSvg.ParcelNumber}" : $"Generate executive brief for parcel {parcelSvg.ParcelNumber}", "generate_executive_brief")],
            ContextFeatureIds = parcelSvg.ClassifiedParcels?.Select(piece => piece.FeatureId).ToArray() ?? [parcelSvg.FeatureId],
            ContextLayoutTarget = parcelId,
            ContextScopeLabel = parcelSvg.IsGroup ? (requestedIds is not null ? scopeLabel : parcelSvg.ParcelNumber) : null,
            ContextParcelLabel = parcelSvg.IsGroup ? null : parcelSvg.ParcelNumber,
            ContextDistrict = parcelSvg.District
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
