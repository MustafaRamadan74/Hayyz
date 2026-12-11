using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Api.Optimization.Services;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #10: Calls isolated Google OR-Tools MILP engine via OrEngineClient
/// to generate a mathematically optimal ACUD portfolio command plan (Track / Release / Service / Hold).
/// </summary>
public sealed class OptimizeLandPortfolioTool(OrEngineClient orEngine) : IAssistantTool
{
    public string Name => "optimize_land_portfolio";
    public string Description => "Run isolated Google OR-Tools MILP engine for land tracking, release & service optimization.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var district = GetString(args, "district");
        var wRisk = GetDouble(args, "w_risk") ?? 0.40;
        var wRelease = GetDouble(args, "w_release") ?? 0.35;
        var wService = GetDouble(args, "w_service") ?? 0.25;
        var maxTrack = GetInt(args, "max_tracking_capacity") ?? 10;
        var antiCannib = GetDouble(args, "anti_cannibalization_dist") ?? 100.0;

        var plan = await orEngine.OptimizeAsync(
            actor,
            new OrSolveParams(district, wRisk, wRelease, wService, maxTrack, antiCannib, 800.0, 0.0),
            token);

        var highlightIds = plan.Assignments
            .Where(a => a.Action != "hold")
            .Select(a => a.FeatureId)
            .ToArray();

        var answerEn = $"OR-Tools ({plan.SolverBackend}) solved **{plan.Status}** in **{plan.SolveTimeMs} ms**: assigned **{plan.Summary.TrackedCount}** parcels to Priority Follow-Up, **{plan.Summary.ReleasedCount}** to Investment Release (**{plan.Summary.TotalReleasedAreaSqM:N0} m²** / **{plan.Summary.TotalReleasedAreaFeddan:0.####} Feddan**), and **{plan.Summary.ServiceCount}** to Public Service covering **{plan.Summary.ClustersCoveredCount}/{plan.Summary.ClustersTotalCount}** cluster(s) (**{plan.Summary.PopulationCovered:N0}** residents) while preventing **{plan.Summary.AntiCannibalizationConflictsPrevented}** spatial cannibalization conflict pairs.";
        var answerAr = $"حقق محرك بحوث العمليات ({plan.SolverBackend}) الحل **{plan.Status}** في **{plan.SolveTimeMs} ملي ثانية**: توجيه **{plan.Summary.TrackedCount}** قطعة للمتابعة الإجرائية، وترشيح **{plan.Summary.ReleasedCount}** قطعة للطرح الاستثماري (**{plan.Summary.TotalReleasedAreaSqM:N0} م²** / **{plan.Summary.TotalReleasedAreaFeddan:0.####} فدان**)، وتخصيص **{plan.Summary.ServiceCount}** قطعة خدمة عامة تغطي **{plan.Summary.ClustersCoveredCount}/{plan.Summary.ClustersTotalCount}** تجمعات (**{plan.Summary.PopulationCovered:N0}** نسمة) مع منع **{plan.Summary.AntiCannibalizationConflictsPrevented}** تداخلاً مكانياً.";
        if (plan.Status is not ("OPTIMAL" or "FEASIBLE"))
        {
            answerEn = $"The solver returned **{plan.Status}**. There is no feasible plan to adopt for this run.";
            answerAr = $"أعاد المحرك الحالة **{plan.Status}**. لا توجد خطة قابلة للاعتماد في هذه المحاولة.";
        }

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "optimization",
            SummaryFacts = new
            {
                plan.PlanId,
                plan.Status,
                plan.SolverBackend,
                plan.SolveTimeMs,
                plan.OptimalityGap,
                plan.Summary
            },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis =
            [
                new("or_track", "Priority Follow-Up", "متابعة التعثرات", $"{plan.Summary.TrackedCount} parcels", $"Tracked risk score: {plan.Summary.TotalValueAtRiskAddressed:N1}", $"مجموع مؤشرات مخاطر القطع المتابَعة: {plan.Summary.TotalValueAtRiskAddressed:N1}", "red"),
                new("or_release", "Investment Release", "طرح استثماري", $"{plan.Summary.ReleasedCount} ({plan.Summary.TotalReleasedAreaFeddan:0.##} Fed)", $"{plan.Summary.TotalReleasedAreaSqM:N0} m² · Anti-Cannib OK", $"{plan.Summary.TotalReleasedAreaSqM:N0} م² · بدون تآكل", "ink"),
                new("or_service", "Service Coverage (800m)", "التغطية الخدمية 800م", $"{plan.Summary.ClustersCoveredCount}/{plan.Summary.ClustersTotalCount}", $"{plan.Summary.PopulationCovered:N0} residents · {plan.SolveTimeMs} ms", $"{plan.Summary.PopulationCovered:N0} مستفيد · {plan.SolveTimeMs} مللي ث", "amber")
            ],
            Breakdown =
            [
                new("Track / Intervention", "مسار المتابعة الهندسية", pct(plan.Summary.TrackedCount), plan.Summary.TrackedCount, $"{plan.Summary.TrackedCount} parcels", $"{plan.Summary.TrackedCount} قطعة"),
                new("Investment Release", "طرح للاستثمار العقاري", pct(plan.Summary.ReleasedCount), plan.Summary.ReleasedCount, $"{plan.Summary.TotalReleasedAreaSqM:N0} m²", $"{plan.Summary.TotalReleasedAreaSqM:N0} م²"),
                new("Service Allocation", "تخصيص خدمات ومرافق", pct(plan.Summary.ServiceCount), plan.Summary.ServiceCount, $"{plan.Summary.PopulationCovered:N0} residents", $"{plan.Summary.PopulationCovered:N0} نسمة")
            ],
            Sources = plan.Assignments.Where(a => a.Action != "hold").Take(8).Select(a =>
                new AssistantSource(a.FeatureId, 1, a.ParcelNumber, a.District, a.AreaSqM, a.Action, $"/api/v1/features/{a.FeatureId}")).ToArray(),
            Optimization = plan,
            HighlightFeatureIds = highlightIds,
            HighlightReasonEn = $"OR Plan {plan.Status}: {plan.Summary.TrackedCount} Track · {plan.Summary.ReleasedCount} Release · {plan.Summary.ServiceCount} Service",
            HighlightReasonAr = $"خطة OR ({plan.Status}): {plan.Summary.TrackedCount} متابعة · {plan.Summary.ReleasedCount} طرح · {plan.Summary.ServiceCount} خدمات",
            Followups =
            [
                new("Focus More on Risk Mitigation", "سيناريو أولوية معالجة المخاطر", "Optimize portfolio with w_risk=0.75, w_release=0.15, w_service=0.10", "optimize_land_portfolio", PlanId: plan.PlanId),
                new("Run Data Quality Audit", "فحص جودة البيانات", "Audit data quality", "run_data_quality_audit", PlanId: plan.PlanId)
            ],
            ContextPlanId = plan.PlanId,
            ContextDistrict = district ?? context.ActiveDistrict
        };

        double pct(int part)
        {
            var tot = plan.Assignments.Length;
            return tot > 0 ? Math.Round(part * 100.0 / tot, 1) : 0;
        }
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static double? GetDouble(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
    private static int? GetInt(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i) ? i : null;
}
