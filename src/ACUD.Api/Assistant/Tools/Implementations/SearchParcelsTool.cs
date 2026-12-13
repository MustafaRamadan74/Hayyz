using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

public sealed class SearchParcelsTool(ACUDDbContext db) : IAssistantTool
{
    public string Name => "search_parcels";
    public string Description => "Search parcels with Arabic/English normalization, institutional aliases, and Feddan (4200.8335 m2) filtering.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        if (GetBool(args, "district_summary") == true)
            return await SummarizeDistrictsAsync(actor, token);

        var query = GetString(args, "query");
        var district = GetString(args, "district");
        var developer = GetString(args, "developer");
        var landuse = GetString(args, "landuse");
        var minAreaM2 = GetDouble(args, "min_area_m2");
        var maxAreaM2 = GetDouble(args, "max_area_m2");
        var minAreaFeddan = GetDouble(args, "min_area_feddan");
        var maxAreaFeddan = GetDouble(args, "max_area_feddan");
        var licenseStatus = GetString(args, "license_status");
        var isAllParcels = GetBool(args, "is_all_parcels") ?? false;

        // Pronoun fallback only if user asks vaguely about current active parcel
        if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(district)
            && string.IsNullOrWhiteSpace(developer) && string.IsNullOrWhiteSpace(landuse)
            && minAreaM2 is null && maxAreaM2 is null && minAreaFeddan is null && maxAreaFeddan is null
            && string.IsNullOrWhiteSpace(licenseStatus) && !isAllParcels && !string.IsNullOrWhiteSpace(context.ActiveParcelLabel))
        {
            query = context.ActiveParcelLabel;
        }

        var json = await db.Database.SqlQuery<string>($"""
            SELECT gis.assistant_search_parcels(
                {actor},
                {query},
                {district},
                {developer},
                {landuse},
                {minAreaM2},
                {maxAreaM2},
                {minAreaFeddan},
                {maxAreaFeddan},
                {licenseStatus},
                {isAllParcels},
                60
            ) AS "Value"
            """).SingleAsync(token);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var totalMatches = root.GetProperty("totalMatches").GetInt32();
        var totalAreaSqM = root.GetProperty("totalAreaSqM").GetDouble();
        var totalAreaFeddan = root.GetProperty("totalAreaFeddan").GetDouble();
        var itemsEl = root.GetProperty("items");

        if (totalMatches == 0)
        {
            var term = query ?? district ?? developer ?? landuse ?? "requested filter";
            return new ToolExecutionResult
            {
                Status = "NotRegistered",
                ToolName = Name,
                Mode = "parcel",
                SummaryFacts = new { query = term, totalMatches = 0 },
                ContextFeatureIds = [],
                ContextScopeLabel = context.Language == "ar" ? "نتائج البحث (٠ قطعة)" : "Parcel search results (0)",
                AnswerEn = $"Not registered in ACUD database: no authorized parcel matches \"{term}\".",
                AnswerAr = $"غير مسجل في قاعدة بيانات ACUD: لا توجد قطعة مطابقة لـ \"{term}\" ضمن صلاحياتك.",
                Kpis =
                [
                    new("matches", "Matching Parcels", "القطع المطابقة", "0", "Strict PostgreSQL lookup", "بحث حتمي من القاعدة", "ink")
                ],
                Followups =
                [
                    new("Show All Parcels Table", "عرض جدول جميع الأراضي", "اعرض جميع الأراضي في جدول", "query_filtered_table"),
                    new("Run Data Quality Audit", "تشغيل فحص جودة البيانات", "فحص جودة البيانات لكل الأراضي", "run_data_quality_audit")
                ]
            };
        }

        var items = itemsEl.EnumerateArray().Select(it => new
        {
            FeatureId = it.GetProperty("featureId").GetGuid(),
            Version = it.GetProperty("version").GetInt64(),
            ParcelNumber = it.GetProperty("parcelNumber").GetString() ?? "Parcel",
            District = it.GetProperty("district").GetString(),
            Project = it.TryGetProperty("project", out var pr) ? pr.GetString() : null,
            Developer = it.TryGetProperty("developer", out var dv) ? dv.GetString() : null,
            LandUse = it.TryGetProperty("landUse", out var lu) ? lu.GetString() : null,
            Category = it.GetProperty("category").GetString() ?? "transacted",
            HealthScore = it.GetProperty("healthScore").GetInt32(),
            ColorBand = it.GetProperty("colorBand").GetString() ?? "Blue",
            LicenseStatus = it.GetProperty("licenseStatus").GetInt32(),
            ViolationStatus = it.GetProperty("violationStatus").GetInt32(),
            DocsCount = it.GetProperty("docsCount").GetInt32(),
            AreaSqM = it.GetProperty("areaSqM").GetDouble(),
            AreaFeddan = it.GetProperty("areaFeddan").GetDouble(),
            Extent = it.GetProperty("extent").EnumerateArray().Select(e => e.GetDouble()).ToArray()
        }).ToArray();

        var first = items[0];
        var unionExtent = new[]
        {
            items.Min(x => x.Extent[0]),
            items.Min(x => x.Extent[1]),
            items.Max(x => x.Extent[2]),
            items.Max(x => x.Extent[3])
        };

        var licensedCount = items.Count(i => i.LicenseStatus is 1 or 3);
        var avgHealth = Math.Round(items.Average(i => i.HealthScore), 1);

        var kpis = totalMatches == 1
            ? new[]
            {
                new AssistantKpi("area", "Parcel Area", "مساحة القطعة", $"{first.AreaSqM:N2} m²",
                    $"{first.AreaFeddan:0.####} Feddan (4200.8335)", $"{first.AreaFeddan:0.####} فدان", "red"),
                new AssistantKpi("health", "Health Score", "مؤشر الجاهزية", $"{first.HealthScore}/100 ({first.ColorBand})",
                    first.LandUse ?? "—", first.LandUse ?? "—", first.HealthScore >= 70 ? "ink" : "amber"),
                new AssistantKpi("docs", "Documents & License", "المستندات والتراخيص", $"{first.DocsCount} docs · Lic:{first.LicenseStatus}",
                    first.Developer ?? "Unassigned", first.Developer ?? "غير مخصص", "amber")
            }
            : new[]
            {
                new AssistantKpi("matches", "Matching Parcels", "القطع المطابقة", $"{totalMatches}",
                    $"{licensedCount} licensed in sample", $"{licensedCount} مرخصة ضمن النتائج", "red"),
                new AssistantKpi("total_area", "Total Area", "إجمالي المساحة", $"{totalAreaSqM:N0} m²",
                    $"{totalAreaFeddan:0.##} Feddan", $"{totalAreaFeddan:0.##} فدان", "ink"),
                new AssistantKpi("health_avg", "Avg Health Score", "متوسط الصحة", $"{avgHealth}/100",
                    $"CRS EPSG:22992", $"إسقاط EPSG:22992", "amber")
            };

        var breakdown = items
            .GroupBy(i => i.District ?? "—")
            .Take(5)
            .Select(g => new AssistantBreakdown(
                g.Key, g.Key,
                Math.Round(g.Count() * 100.0 / Math.Max(1, items.Length), 1),
                g.Count(),
                $"{g.Sum(x => x.AreaSqM):N0} m²",
                $"{g.Sum(x => x.AreaSqM):N0} م²"))
            .ToArray();

        Dictionary<string, string>? facts = totalMatches == 1
            ? new Dictionary<string, string>
            {
                ["parcel_number"] = first.ParcelNumber,
                ["district_name"] = first.District ?? "—",
                ["project_name"] = first.Project ?? "—",
                ["developer_name"] = first.Developer ?? "—",
                ["landuse"] = first.LandUse ?? "—",
                ["total_area_m2"] = $"{first.AreaSqM:N2} m²",
                ["total_area_feddan"] = $"{first.AreaFeddan:0.####} Feddan",
                ["license_status"] = first.LicenseStatus.ToString(),
                ["violation_status"] = first.ViolationStatus.ToString(),
                ["health_score"] = $"{first.HealthScore}/100 ({first.ColorBand})",
                ["documents_count"] = first.DocsCount.ToString()
            }
            : null;

        var sources = items.Take(8).Select(i => new AssistantSource(
            i.FeatureId, i.Version, i.ParcelNumber, i.District, i.AreaSqM, i.Category, $"/api/v1/features/{i.FeatureId}")).ToArray();

        var answerEn = totalMatches == 1
            ? $"Parcel **{first.ParcelNumber}** in **{first.District}** covers **{first.AreaSqM:N2} m²** ({first.AreaFeddan:0.####} Feddan) with land use **{first.LandUse}**, health score **{first.HealthScore}/100 ({first.ColorBand})**, and **{first.DocsCount}** attached document(s)."
            : $"Found **{totalMatches}** authorized parcel(s) spanning **{totalAreaSqM:N2} m²** ({totalAreaFeddan:0.####} Feddan) across matching ACUD records, led by **{first.ParcelNumber}** ({first.District}).";

        var answerAr = totalMatches == 1
            ? $"القطعة **{first.ParcelNumber}** في **{first.District}** بمساحة **{first.AreaSqM:N2} م²** (**{first.AreaFeddan:0.####} فدان**) ونشاط **{first.LandUse}**، مؤشر جاهزيتها **{first.HealthScore}/100 ({first.ColorBand})** وبها **{first.DocsCount}** مستندات."
            : $"تم العثور على **{totalMatches}** قطعة مطابقة بإجمالي مساحة **{totalAreaSqM:N2} م²** (**{totalAreaFeddan:0.####} فدان**) في سجلات ACUD، ومن أبرزها **{first.ParcelNumber}** ({first.District}).";

        var followups = totalMatches == 1
            ? new AssistantSuggestedAction[]
            {
                new("Generate Vector Layout", "توليد اللوحة المساحية", $"Generate vector layout for {first.ParcelNumber}", "generate_parcel_layout", FeatureId: first.FeatureId),
                new("Inspect Documents", "استعراض المستندات والملفات", $"Show all documents for parcel {first.ParcelNumber}", "search_documents", FeatureId: first.FeatureId),
                new("Check Parcel History", "عرض سجل التعديلات الهندسية", $"Show edit history and geometry diff for {first.ParcelNumber}", "get_parcel_history", FeatureId: first.FeatureId)
            }
            : new AssistantSuggestedAction[]
            {
                new("Compare Top Two", "مقارنة أول قطعتين", $"Compare {items[0].ParcelNumber} and {items[Math.Min(1, items.Length - 1)].ParcelNumber}", "compare_entities"),
                new("Open Full Filter Table", "عرض في جدول التصدير", "Show matching parcels in paginated table", "query_filtered_table")
            };

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = totalMatches == 1 ? "parcel" : "portfolio",
            SummaryFacts = new { totalMatches, totalAreaSqM, totalAreaFeddan, sample = items.Take(8) },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis = kpis,
            Breakdown = breakdown,
            Facts = facts,
            Sources = sources,
            HighlightFeatureIds = items.Select(i => i.FeatureId).Take(30).ToArray(),
            HighlightExtent = unionExtent,
            HighlightReasonEn = totalMatches == 1 ? $"Highlighted parcel {first.ParcelNumber}" : $"Highlighted {items.Length} matching parcels",
            HighlightReasonAr = totalMatches == 1 ? $"تظليل القطعة {first.ParcelNumber}" : $"تظليل {items.Length} قطعة مطابقة",
            Followups = followups,
            ContextFeatureIds = root.GetProperty("featureIds").Deserialize<Guid[]>() ?? [],
            ContextScopeLabel = context.Language == "ar" ? $"نتائج البحث ({totalMatches} قطعة)" : $"Parcel search results ({totalMatches})",
            ContextParcelLabel = totalMatches == 1 && district is null ? first.ParcelNumber : null,
            ContextDistrict = district ?? (items.Select(i => i.District).Distinct().Count() == 1 ? first.District : null),
            ContextDeveloper = developer
        };
    }

    private async Task<ToolExecutionResult> SummarizeDistrictsAsync(Guid actor, CancellationToken token)
    {
        var districts = await db.Database.SqlQuery<DistrictSummary>($"""
            SELECT trim(p.district) AS "District", count(*)::int AS "ParcelCount",
                   sum(coalesce(nullif(p.attributes->>'total_area','')::double precision,public.ST_Area(p.shape))) AS "AreaSqM"
            FROM catalog.feature_read p JOIN gis.feature_registry r USING(feature_id)
            WHERE p.layer_id='cp_parcel' AND NOT r.archived AND nullif(trim(p.district),'') IS NOT NULL
                AND docs.feature_has_grant(p.feature_id,{actor},'View')
            GROUP BY trim(p.district)
            ORDER BY trim(p.district)
            """).ToListAsync(token);
        return new ToolExecutionResult
        {
            Status = districts.Count > 0 ? "Answered" : "NoEvidence", ToolName = Name, Mode = "district_summary",
            AnswerAr = districts.Count == 0 ? "مفيش أحياء مسجلة ضمن القطع المتاحة لك."
                : string.Join("\n\n", districts.Select(d => $"**{d.District}** — {d.ParcelCount} قطعة · {d.AreaSqM:N2} م² · {d.AreaSqM / 4200.8335:N3} فدان")),
            AnswerEn = districts.Count == 0 ? "No districts are registered for your authorized parcels."
                : string.Join("\n\n", districts.Select(d => $"**{d.District}** — {d.ParcelCount} parcels · {d.AreaSqM:N2} m² · {d.AreaSqM / 4200.8335:N3} feddan")),
            SummaryFacts = new { districts }
        };
    }

    private sealed record DistrictSummary(string District, int ParcelCount, double AreaSqM);

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() : null;
    private static double? GetDouble(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number
            ? p.GetDouble() : null;
    private static bool? GetBool(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? p.GetBoolean() : null;
}
