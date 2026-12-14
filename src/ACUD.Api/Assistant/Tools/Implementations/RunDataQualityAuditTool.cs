using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #8: Category-aware data quality audit (Section 5 & Phase 03).
/// Enforces general geometry/attribute checks on all parcels, transacted-only checks on allocated parcels
/// (never firing false alarms on untransacted land), and flags overdue tasks beyond threshold_days with 1-Click Fix links.
/// </summary>
public sealed class RunDataQualityAuditTool(ACUDDbContext db) : IAssistantTool
{
    public string Name => "run_data_quality_audit";
    public string Description => "Category-aware spatial & administrative data quality audit with 1-Click Fix links.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var district = GetString(args, "district");
        var category = GetString(args, "category");
        var thresholdDays = GetInt(args, "threshold_days") ?? 7;

        var json = await db.Database.SqlQuery<string>($"""
            SELECT gis.assistant_data_quality_audit({actor}, {district}, {category}, {thresholdDays}) AS "Value"
            """).SingleAsync(token);

        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var audit = JsonSerializer.Deserialize<AssistantQualityAuditPayload>(json, opts)!;
        var cleanPct = audit.AuditedCount > 0 ? Math.Round(audit.CleanCount * 100.0 / audit.AuditedCount, 1) : 100.0;

        using var payload = JsonDocument.Parse(json);
        var highlightIds = payload.RootElement.GetProperty("featureIds").Deserialize<Guid[]>() ?? [];
        var sources = audit.Items.Take(6).Select(i => new AssistantSource(
            i.FeatureId, 1, i.ParcelNumber, i.District, i.AreaSqM, i.Category, $"/api/v1/features/{i.FeatureId}")).ToArray();

        var missingDocs = audit.GapCounts.GetValueOrDefault("transactedMissingDocs");
        var unlicensed = audit.GapCounts.GetValueOrDefault("transactedUnlicensed");
        var missingDev = audit.GapCounts.GetValueOrDefault("transactedMissingDeveloper");
        var overdue = audit.GapCounts.GetValueOrDefault("overdueTasks");
        var invalidGeom = audit.GapCounts.GetValueOrDefault("invalidGeometry");

        var answerEn = $"Category-aware audit checked **{audit.AuditedCount}** parcel(s): **{audit.CleanCount}** clean ({cleanPct}%), **{audit.FlaggedCount}** flagged with gaps (Transacted missing docs: **{missingDocs}**, Transacted unlicensed/delayed: **{unlicensed}**, Invalid geometry: **{invalidGeom}**, Overdue >{audit.ThresholdDays}d: **{overdue}**).";
        var answerAr = $"تم تدقيق جودة البيانات (بمراعاة التصنيف) لـ **{audit.AuditedCount}** قطعة: منها **{audit.CleanCount}** سليمة (**{cleanPct}%**)، و**{audit.FlaggedCount}** قطعة بها نواقص حقيقية (مستندات متصرف فيها: **{missingDocs}**، تراخيص متأخرة/مفقودة: **{unlicensed}**، عيوب هندسية: **{invalidGeom}**، مهام متأخرة >{audit.ThresholdDays} يوم: **{overdue}**).";

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "audit",
            SummaryFacts = audit,
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis =
            [
                new("audit_clean", "Quality Compliance", "نسبة سلامة البيانات", $"{cleanPct}%", $"{audit.CleanCount}/{audit.AuditedCount} clean parcels", $"{audit.CleanCount} من {audit.AuditedCount} قطعة سليمة", cleanPct >= 80 ? "ink" : "amber"),
                new("audit_flagged", "Flagged Parcels", "قطع بها نواقص", audit.FlaggedCount.ToString(), $"Missing docs {missingDocs} · Lic {unlicensed}", $"مستندات {missingDocs} · تراخيص {unlicensed}", "red"),
                new("audit_overdue", $"Overdue Tasks (>{audit.ThresholdDays}d)", $"مهام متأخرة (>{audit.ThresholdDays} يوم)", overdue.ToString(), $"Missing developer: {missingDev}", $"نقص مطور: {missingDev}", "amber")
            ],
            Breakdown =
            [
                new("Transacted Unlicensed / Delayed", "تراخيص غير سارية/متأخرة (المتصرف فيها)", audit.AuditedCount > 0 ? Math.Round(unlicensed * 100.0 / audit.AuditedCount, 1) : 0, unlicensed, $"{unlicensed} parcels", $"{unlicensed} قطعة"),
                new("Transacted Missing Docs", "نقص مستندات (المتصرف فيها فقط)", audit.AuditedCount > 0 ? Math.Round(missingDocs * 100.0 / audit.AuditedCount, 1) : 0, missingDocs, $"{missingDocs} parcels", $"{missingDocs} قطعة"),
                new("Overdue Follow-up Tasks", "مهام متابعة تجاوزت المهلة", audit.AuditedCount > 0 ? Math.Round(overdue * 100.0 / audit.AuditedCount, 1) : 0, overdue, $"{overdue} parcels", $"{overdue} قطعة")
            ],
            Sources = sources,
            QualityAudit = audit,
            HighlightFeatureIds = highlightIds,
            HighlightReasonEn = $"Highlighted {highlightIds.Length} parcels flagged by Data Quality Audit",
            HighlightReasonAr = $"تظليل {highlightIds.Length} قطعة ذات نواقص في فحص الجودة",
            Followups =
            [
                new("Executive Quality Brief", "تقرير موجز تنفيذي", "Generate executive brief for portfolio", "generate_executive_brief")
            ],
            ContextFeatureIds = highlightIds,
            ContextAuditFlaggedIds = highlightIds,
            ContextAuditCleanIds = payload.RootElement.GetProperty("cleanFeatureIds").Deserialize<Guid[]>() ?? [],
            ContextScopeLabel = context.Language == "ar" ? $"القطع ذات النواقص في تدقيق الجودة ({highlightIds.Length})"
                : $"Data Quality Audit — {highlightIds.Length} flagged parcels",
            ContextDistrict = district
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static int? GetInt(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i) ? i : null;
}
