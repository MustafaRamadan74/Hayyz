using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #9: Compiles an executive briefing directly from gis.cp_parcel & gis.parcel_health_scores
/// strictly grounded in live PostgreSQL metrics, ready for formal board printing.
/// </summary>
public sealed class GenerateExecutiveBriefTool(ACUDDbContext db) : IAssistantTool
{
    public string Name => "generate_executive_brief";
    public string Description => "Generate formal board-grade executive brief from live portfolio/district/parcel metrics and health scores.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var level = (GetString(args, "level") ?? "portfolio").Trim().ToLowerInvariant();
        if (level is not ("portfolio" or "district" or "parcel")) level = "portfolio";

        var targetId = GetString(args, "target_id")?.Trim();
        var language = (GetString(args, "language") ?? context.Language).Trim().ToLowerInvariant();
        var arabic = language == "ar";

        if (level == "parcel" && string.IsNullOrWhiteSpace(targetId))
            targetId = context.ActiveParcelLabel;
        if (level == "district" && string.IsNullOrWhiteSpace(targetId))
            targetId = context.ActiveDistrict;

        var rows = await db.Database.SqlQuery<BriefParcelRow>($"""
            WITH filter_ctx AS (
                SELECT catalog.normalize_ar(catalog.resolve_alias('district', {targetId})) AS dist_canon,
                       catalog.normalize_ar({targetId}) AS raw_norm
            )
            SELECT hs.feature_id AS "FeatureId",
                   hs.parcel_number AS "ParcelNumber",
                   hs.district_name AS "District",
                   coalesce(hs.developer_name, 'غير مخصص') AS "Developer",
                   hs.landuse_label AS "LandUse",
                   hs.category AS "Category",
                   hs.score AS "Score",
                   hs.color_band AS "ColorBand",
                   hs.license_status AS "LicenseStatus",
                   hs.violation_status AS "ViolationStatus",
                   hs.area_sqm AS "AreaSqM",
                   hs.area_feddan AS "AreaFeddan",
                   hs.value_at_risk AS "ValueAtRisk",
                   hs.release_value AS "ReleaseValue"
            FROM gis.parcel_health_scores({actor}) hs
            CROSS JOIN filter_ctx fc
            WHERE ({level} = 'portfolio')
               OR ({level} = 'district' AND ({targetId}::text IS NULL OR catalog.normalize_ar(hs.district_name) LIKE '%' || fc.dist_canon || '%'))
               OR ({level} = 'parcel' AND ({targetId}::text IS NULL OR hs.feature_id::text = {targetId} OR catalog.normalize_ar(hs.parcel_number) = fc.raw_norm))
            ORDER BY hs.score ASC, hs.area_sqm DESC
            """).ToListAsync(token);

        if (rows.Count == 0)
        {
            return new ToolExecutionResult
            {
                Status = "NotRegistered",
                ToolName = Name,
                Mode = "brief",
                SummaryFacts = new { level, targetId, found = false },
                AnswerEn = $"Not registered in ACUD database: no parcels found for executive brief target \"{targetId}\".",
                AnswerAr = $"غير مسجل في قاعدة بيانات ACUD: لا توجد بيانات لهدف الموجز التنفيذي \"{targetId}\"."
            };
        }

        var count = rows.Count;
        var totalSqM = Math.Round(rows.Sum(r => r.AreaSqM), 2);
        var totalFeddan = Math.Round(totalSqM / 4200.8335, 4);
        var avgHealth = Math.Round(rows.Average(r => r.Score), 1);
        var green = rows.Count(r => r.ColorBand == "Green");
        var blue = rows.Count(r => r.ColorBand == "Blue");
        var yellow = rows.Count(r => r.ColorBand == "Yellow");
        var red = rows.Count(r => r.ColorBand == "Red");
        var licensed = rows.Count(r => r.LicenseStatus is 1 or 3);
        var violations = rows.Count(r => r.ViolationStatus > 0);
        var scopeLabel = level == "portfolio" ? (arabic ? "كامل محفظة العاصمة الإدارية" : "Full ACUD NAC Portfolio") : (targetId ?? level);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm");

        var answerEn = $"EXECUTIVE BRIEF ({scopeLabel}) — **{count} parcel(s)** spanning **{totalSqM:N2} m²** (**{totalFeddan:0.####} Feddan**). Mean Health Index: **{avgHealth}/100** (Green/Stable: **{green}**, Blue/Ready: **{blue}**, Yellow/Follow-Up: **{yellow}**, Red/Critical: **{red}**). Licensed compliance: **{licensed}/{count}**, active violations: **{violations}**. [Verified Source: ACUD PostgreSQL/PostGIS · {stamp} UTC]";
        var answerAr = $"الموجز التنفيذي ({scopeLabel}) — إجمالي **{count} قطعة** بمساحة **{totalSqM:N2} م²** (**{totalFeddan:0.####} فدان**). متوسط مؤشر الصحة: **{avgHealth}/100** (أخضر/مستقر: **{green}**، أزرق/جاهز للطرح: **{blue}**، أصفر/تحت المتابعة: **{yellow}**، أحمر/متعثر: **{red}**). عدد القطع المرخصة: **{licensed}** والمخالفات المرصودة: **{violations}**. [المصدر الرسمي: قاعدة بيانات ACUD PostgreSQL/PostGIS · {stamp} UTC]";

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "brief",
            SummaryFacts = new
            {
                level,
                target = scopeLabel,
                parcelCount = count,
                totalAreaSqM = totalSqM,
                totalAreaFeddan = totalFeddan,
                avgHealth,
                green,
                blue,
                yellow,
                red,
                licensed,
                violations,
                timestampUtc = stamp
            },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis =
            [
                new("brief_scope", "Brief Coverage", "نطاق الموجز", $"{count} parcels", $"{totalSqM:N0} m² ({totalFeddan:0.##} Feddan)", $"{totalSqM:N0} م² ({totalFeddan:0.##} فدان)", "red"),
                new("brief_health", "Portfolio Health Index", "متوسط الصحة والجاهزية", $"{avgHealth}/100", $"G:{green} B:{blue} Y:{yellow} R:{red}", $"أخضر {green} · أزرق {blue} · أصفر {yellow} · أحمر {red}", "ink"),
                new("brief_risk", "Compliance & Risks", "الموقف والالتزام", $"{licensed}/{count} Lic", $"{violations} active violation(s)", $"{violations} مخالفة إنشائية", violations > 0 ? "amber" : "ink")
            ],
            Breakdown =
            [
                new("Green — Stable (85-100)", "أخضر — مستقرة ومنتظمة", count > 0 ? Math.Round(green * 100.0 / count, 1) : 0, green, $"{green} parcels", $"{green} قطعة"),
                new("Blue — Ready for Release (70-84)", "أزرق — جاهزة للطرح الاستثماري", count > 0 ? Math.Round(blue * 100.0 / count, 1) : 0, blue, $"{blue} parcels", $"{blue} قطعة"),
                new("Yellow — Under Follow-up (50-69)", "أصفر — تحت المتابعة الإدارية", count > 0 ? Math.Round(yellow * 100.0 / count, 1) : 0, yellow, $"{yellow} parcels", $"{yellow} قطعة"),
                new("Red — Priority / Stalled (<50)", "أحمر — متعثرة / أولوية قصوى", count > 0 ? Math.Round(red * 100.0 / count, 1) : 0, red, $"{red} parcels", $"{red} قطعة")
            ],
            Facts = new Dictionary<string, string>
            {
                ["brief_level"] = level,
                ["target_scope"] = scopeLabel,
                ["feddan_conversion"] = "1 Feddan = 4200.8335 m²",
                ["projection"] = "EPSG:22992 Egypt Red Belt",
                ["generated_utc"] = stamp
            },
            Sources = rows.Take(8).Select(r => new AssistantSource(
                r.FeatureId, 1, r.ParcelNumber, r.District, r.AreaSqM, r.ColorBand, $"/api/v1/features/{r.FeatureId}")).ToArray(),
            HighlightFeatureIds = rows.Where(r => r.ColorBand is "Red" or "Yellow").Select(r => r.FeatureId).Take(30).ToArray(),
            HighlightReasonEn = "Highlighted Yellow/Red priority parcels cited in Executive Brief",
            HighlightReasonAr = "تظليل القطع ذات الأولوية (الصفراء والحمراء) في الموجز التنفيذي",
            Followups =
            [
                new("Optimize Portfolio (OR)", "تشغيل محرك OR لأفضل خطة", $"Optimize land portfolio {(level == "district" && targetId != null ? "for " + targetId : "")}", "optimize_land_portfolio"),
                new("Audit Quality Gaps", "تفاصيل نواقص البيانات", "Run data quality audit", "run_data_quality_audit")
            ]
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private sealed record BriefParcelRow(
        Guid FeatureId,
        string ParcelNumber,
        string District,
        string Developer,
        string LandUse,
        string Category,
        int Score,
        string ColorBand,
        int LicenseStatus,
        int ViolationStatus,
        double AreaSqM,
        double AreaFeddan,
        double ValueAtRisk,
        double ReleaseValue);
}
