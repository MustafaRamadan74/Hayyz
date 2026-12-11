using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #3: Computes all 6 Executive Dashboard KPIs & Governance Queues
/// matching DashboardController verbatim (100% parity with Dashboard screens + PDF Export Token).
/// </summary>
public sealed class GetDashboardMetricsTool(ACUDDbContext db) : IAssistantTool
{
    public string Name => "get_dashboard_metrics";
    public string Description => "Fetch the 6 live Executive Dashboard KPIs including PendingReviewCount & PendingRemovalCount.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var rawDistrict = GetString(args, "district");
        var rawLanduse = GetString(args, "landuse");

        string? resolvedDistrict = null;
        if (!string.IsNullOrWhiteSpace(rawDistrict))
        {
            resolvedDistrict = await db.Database.SqlQuery<string?>($"""
                SELECT catalog.resolve_alias('district', {rawDistrict}) AS "Value"
                """).SingleOrDefaultAsync(token);
        }

        int? resolvedLanduseCode = null;
        if (!string.IsNullOrWhiteSpace(rawLanduse))
        {
            if (int.TryParse(rawLanduse, out var code))
            {
                resolvedLanduseCode = code;
            }
            else
            {
                resolvedLanduseCode = await db.Database.SqlQuery<int?>($"""
                    SELECT code AS "Value" FROM ref.primary_use
                    WHERE catalog.normalize_ar(label) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('landuse', {rawLanduse})) || '%'
                    LIMIT 1
                    """).SingleOrDefaultAsync(token);
            }
        }

        var json = await db.Database.SqlQuery<string>($"""
            SELECT gis.dashboard_summary({actor}, {null}, {null}, {resolvedDistrict}, {resolvedLanduseCode}) AS "Value"
            """).SingleAsync(token);

        var summary = JsonSerializer.Deserialize<DashboardSummary>(json)!;
        var feddanExact = Math.Round(summary.TotalAreaSqM / 4200.8335, 4);
        var transacted = summary.Categories.FirstOrDefault(c => c.Key == "transacted") ?? new("transacted", 0, 0, 0);
        var untransacted = summary.Categories.FirstOrDefault(c => c.Key == "untransacted") ?? new("untransacted", 0, 0, 0);
        var utility = summary.Categories.FirstOrDefault(c => c.Key == "utility") ?? new("utility", 0, 0, 0);

        var openTasksCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM operations.tasks t
            WHERE t.completed_at IS NULL
            """).SingleAsync(token);

        var kpis = new[]
        {
            new AssistantKpi("total_portfolio", "Total Portfolio", "إجمالي المحفظة",
                $"{summary.TotalParcels} parcels", $"{summary.TotalAreaSqM:N0} m² ({feddanExact:0.##} Feddan)",
                $"{summary.TotalAreaSqM:N0} م² ({feddanExact:0.##} فدان)", "red"),
            new AssistantKpi("transacted", "Transacted Lands", "متعامل عليها",
                $"{transacted.Count} ({transacted.Percent}%)", $"{transacted.AreaSqM:N0} m²", $"{transacted.AreaSqM:N0} م²", "ink"),
            new AssistantKpi("untransacted", "Untransacted Reserve", "غير متعامل عليها",
                $"{untransacted.Count} ({untransacted.Percent}%)", $"{untransacted.AreaSqM:N0} m²", $"{untransacted.AreaSqM:N0} م²", "ink"),
            new AssistantKpi("utility", "Utilities & Services", "الخدمات والمرافق",
                $"{utility.Count} ({utility.Percent}%)", $"{utility.AreaSqM:N0} m²", $"{utility.AreaSqM:N0} م²", "amber"),
            new AssistantKpi("licensing", "Licensing Progress", "موقف التراخيص",
                $"{summary.LicensedPercent}% ({summary.LicensedCount})", $"Out of {summary.TotalParcels} parcels", $"من أصل {summary.TotalParcels} قطعة", "ink"),
            new AssistantKpi("governance", "Pending Governance", "الحوكمة والمراجعة",
                $"{summary.PendingReviewCount + summary.PendingRemovalCount}",
                $"Rev {summary.PendingReviewCount} · Rem {summary.PendingRemovalCount} · Tasks {openTasksCount}",
                $"مراجعة {summary.PendingReviewCount} · حذف {summary.PendingRemovalCount} · مهام {openTasksCount}", "red")
        };

        var breakdown = summary.ByDistrict.Take(6).Select(d => new AssistantBreakdown(
            d.District, d.District,
            summary.TotalParcels > 0 ? Math.Round(d.Total * 100.0 / summary.TotalParcels, 1) : 0,
            d.Total,
            $"{d.Transacted}/{d.Total} transacted · {d.AreaSqM:N0} m²",
            $"{d.Transacted}/{d.Total} متعامل عليها · {d.AreaSqM:N0} م²"
        )).ToArray();

        var sources = summary.Parcels.Take(8).Select(p => new AssistantSource(
            p.FeatureId, 1, p.Label, p.District, p.AreaSqM, p.Category, $"/api/v1/features/{p.FeatureId}")).ToArray();

        var answerEn = $"Authorized ACUD Dashboard reports **{summary.TotalParcels} parcels** totaling **{summary.TotalAreaSqM:N0} m²** ({feddanExact:0.##} Feddan): **{transacted.Count}** transacted, **{untransacted.Count}** reserve, **{utility.Count}** utilities, **{summary.LicensedPercent}%** licensed, and **{summary.PendingReviewCount}** pending reviews + **{summary.PendingRemovalCount}** pending removals.";
        var answerAr = $"مؤشرات الداشبورد الرسمية لـ ACUD: إجمالي **{summary.TotalParcels} قطعة** بمساحة **{summary.TotalAreaSqM:N0} م²** (**{feddanExact:0.##} فدان**)، منها **{transacted.Count}** متعامل عليها، **{untransacted.Count}** احتياطي، **{utility.Count}** مرافق، بنسبة تراخيص **{summary.LicensedPercent}%**، و**{summary.PendingReviewCount}** طلب مراجعة و**{summary.PendingRemovalCount}** طلب إزالة معلق.";

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "portfolio",
            SummaryFacts = new
            {
                summary.TotalParcels,
                summary.TotalAreaSqM,
                TotalAreaFeddan = feddanExact,
                summary.LicensedCount,
                summary.LicensedPercent,
                summary.PendingReviewCount,
                summary.PendingRemovalCount,
                OpenTasksCount = openTasksCount,
                Categories = summary.Categories,
                Districts = summary.ByDistrict
            },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis = kpis,
            Breakdown = breakdown,
            Sources = sources,
            Followups =
            [
                new("Run Portfolio OR Plan", "توليد خطة التحسين (OR)", "Optimize land portfolio using OR-Tools", "optimize_land_portfolio"),
                new("Audit Data Quality", "فحص جودة البيانات", "Run data quality audit on transacted parcels", "run_data_quality_audit"),
                new("Open Full Table & Excel", "تصدير جدول المحفظة Excel", "Show all parcels in paginated export table", "query_filtered_table")
            ],
            ContextDistrict = resolvedDistrict ?? context.ActiveDistrict
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
