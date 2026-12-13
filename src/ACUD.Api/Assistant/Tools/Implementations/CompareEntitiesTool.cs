using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #5: Side-by-side comparison across parcels, districts, or developers.
/// Explicitly flags any unregistered entity and converts areas at 4200.8335 m2/Feddan.
/// </summary>
public sealed class CompareEntitiesTool(ACUDDbContext db) : IAssistantTool
{
    public string Name => "compare_entities";
    public string Description => "Compare 2+ parcels, districts, or developers deterministically.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var entityType = (GetString(args, "entity_type") ?? "district").Trim().ToLowerInvariant();
        if (entityType is not ("parcel" or "district" or "developer"))
            entityType = "district";

        var entityIds = new List<string>();
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("entity_ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var v = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(v))
                    entityIds.Add(v);
            }
        }

        // Pronoun fallback when user says "Compare it with NAC-B-05"
        if (entityType == "parcel" && entityIds.Count == 1 && !string.IsNullOrWhiteSpace(context.ActiveParcelLabel)
            && !string.Equals(entityIds[0], context.ActiveParcelLabel, StringComparison.OrdinalIgnoreCase))
        {
            entityIds.Insert(0, context.ActiveParcelLabel);
        }

        var idArray = entityIds.ToArray();
        var json = await db.Database.SqlQuery<string>($"""
            SELECT gis.assistant_compare({actor}, {entityType}, {idArray}) AS "Value"
            """).SingleAsync(token);

        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var comparison = JsonSerializer.Deserialize<AssistantComparisonPayload>(json, opts)!;
        var registered = comparison.Items.Where(i => i.RegisteredInSystem).ToArray();
        var missing = comparison.Items.Where(i => !i.RegisteredInSystem).ToArray();

        var highlightIds = registered.SelectMany(i => i.FeatureIds).Distinct().ToArray();
        var topItem = registered.OrderByDescending(i => i.TotalAreaSqM).FirstOrDefault();

        var kpis = registered.Take(3).Select((it, idx) => new AssistantKpi(
            $"cmp_{idx}",
            it.ResolvedEntity,
            it.ResolvedEntity,
            $"{it.TotalAreaSqM:N0} m² ({it.ParcelCount})",
            $"{it.TotalAreaFeddan:0.##} Feddan · {it.LicensedPercent}% Lic",
            $"{it.TotalAreaFeddan:0.##} فدان · {it.LicensedPercent}% مرخص",
            idx == 0 ? "red" : idx == 1 ? "ink" : "amber")).ToArray();

        var breakdown = registered.Select(it => new AssistantBreakdown(
            it.ResolvedEntity,
            it.ResolvedEntity,
            it.LicensedPercent,
            it.ParcelCount,
            $"{it.TotalAreaSqM:N0} m² ({it.TotalAreaFeddan:0.##} Feddan) · Health {it.AvgHealthScore}",
            $"{it.TotalAreaSqM:N0} م² ({it.TotalAreaFeddan:0.##} فدان) · صحة {it.AvgHealthScore}")).ToArray();

        var missingWarningEn = missing.Length > 0
            ? $" Note: {string.Join(", ", missing.Select(m => $"\"{m.RequestedInput}\""))} is not registered in ACUD."
            : string.Empty;
        var missingWarningAr = missing.Length > 0
            ? $" تنبيه: ({string.Join("، ", missing.Select(m => m.RequestedInput))}) غير مسجل في منظومة ACUD."
            : string.Empty;

        var answerEn = registered.Length == 0
            ? $"None of the requested {entityType} entities are registered in ACUD."
            : $"Compared **{registered.Length}** {entityType}(s): **{topItem!.ResolvedEntity}** leads with **{topItem.TotalAreaSqM:N2} m²** ({topItem.TotalAreaFeddan:0.####} Feddan) across **{topItem.ParcelCount}** parcel(s) and **{topItem.LicensedPercent}%** licensing.{missingWarningEn}";

        var answerAr = registered.Length == 0
            ? $"لم يتم العثور على كيانات مسجلة في ACUD مطابقة لعناصر المقارنة المطلوبة."
            : $"تمت مقارنة **{registered.Length}** عناصر: يتصدر **{topItem!.ResolvedEntity}** بمساحة **{topItem.TotalAreaSqM:N2} م²** (**{topItem.TotalAreaFeddan:0.####} فدان**) موزعة على **{topItem.ParcelCount}** قطعة بنسبة ترخيص **{topItem.LicensedPercent}%**.{missingWarningAr}";

        var sources = new List<AssistantSource>();
        foreach (var item in registered)
        {
            foreach (var fid in item.FeatureIds.Take(2))
            {
                sources.Add(new AssistantSource(fid, 1, item.ResolvedEntity, item.ResolvedEntity, item.TotalAreaSqM, entityType, $"/api/v1/features/{fid}"));
            }
        }

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "comparison",
            SummaryFacts = new { comparison, comparedCount = registered.Length },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis = kpis,
            Breakdown = breakdown,
            Sources = sources.ToArray(),
            Comparison = comparison,
            HighlightFeatureIds = highlightIds,
            ContextFeatureIds = highlightIds,
            ContextScopeLabel = context.Language == "ar" ? $"نتائج المقارنة ({highlightIds.Length} قطعة)" : $"Compared parcels ({highlightIds.Length})",
            HighlightReasonEn = $"Highlighted {highlightIds.Length} parcels included in comparison",
            HighlightReasonAr = $"تظليل {highlightIds.Length} قطعة ضمن المقارنة",
            Followups =
            [
                new("Run Quality Audit", "فحص جودة بيانات المقارنة", $"Run data quality audit for {registered.FirstOrDefault()?.ResolvedEntity ?? "all districts"}", "run_data_quality_audit"),
            ],
            ContextDistrict = entityType == "district" && registered.Length > 0 ? registered[0].ResolvedEntity : context.ActiveDistrict,
            ContextDeveloper = entityType == "developer" && registered.Length > 0 ? registered[0].ResolvedEntity : context.ActiveDeveloper
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
