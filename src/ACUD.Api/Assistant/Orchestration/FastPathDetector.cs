using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Assistant.Tools.Common;

namespace ACUD.Api.Assistant.Orchestration;

public sealed record FastPathRoute(string ToolName, JsonElement Arguments, string Reason);

/// <summary>
/// High-speed Regex & explicit UI action detector (Layer 3).
/// Bypasses OpenRouter LLM completely (< 100ms, $0 cost) for direct parcel codes, quick-action buttons,
/// or explicit "all parcels" inventory triggers.
/// </summary>
public sealed partial class FastPathDetector
{
    public FastPathRoute? TryDetect(
        string question,
        string? explicitParcel,
        Guid? explicitFeatureId,
        string? actionOverride,
        ToolExecutionContext context)
    {
        // 1. Explicit UI deterministic triggers (quick action cards, sliders, pagination/export actions)
        if (!string.IsNullOrWhiteSpace(actionOverride))
        {
            var normalizedAction = actionOverride.Trim().ToLowerInvariant();
            if (normalizedAction is "dashboard_metrics" or "get_dashboard_metrics")
                return Route("get_dashboard_metrics", new { district = context.ActiveDistrict, landuse = (string?)null, date_from = (string?)null, date_to = (string?)null }, "ui_action");
            if (normalizedAction is "data_quality_audit" or "run_data_quality_audit")
                return Route("run_data_quality_audit", new { district = context.ActiveDistrict, category = (string?)null, threshold_days = 7 }, "ui_action");
            if (normalizedAction is "optimize_portfolio" or "optimize_land_portfolio")
                return Route("optimize_land_portfolio", new { district = context.ActiveDistrict, w_risk = 0.40, w_release = 0.35, w_service = 0.25, max_tracking_capacity = 10, anti_cannibalization_dist = 100.0 }, "ui_action");
            if (normalizedAction is "all_parcels_table" or "query_filtered_table")
                return Route("query_filtered_table", new { filters = EmptyFilters(), sort_by = "parcel_number", sort_order = "asc", page = 1, page_size = 50 }, "ui_action");
            if (normalizedAction is "executive_brief" or "generate_executive_brief")
                return Route("generate_executive_brief", new { level = context.ActiveParcelLabel is not null ? "parcel" : "portfolio", target_id = context.ActiveParcelLabel, language = context.Language }, "ui_action");
        }

        // 2. Explicit FeatureId selected from map/choose-parcel UI
        if (explicitFeatureId is Guid fid)
        {
            return Route("search_parcels", new
            {
                query = fid.ToString("D"),
                district = (string?)null,
                developer = (string?)null,
                landuse = (string?)null,
                min_area_m2 = (double?)null,
                max_area_m2 = (double?)null,
                min_area_feddan = (double?)null,
                max_area_feddan = (double?)null,
                license_status = (string?)null,
                is_all_parcels = false
            }, "explicit_feature_id");
        }

        var normalized = NormalizeDigits(question.Trim());

        // 3. Explicit Parcel field supplied AND question does not ask specifically for layout/history/documents/brief/compare
        if (!string.IsNullOrWhiteSpace(explicitParcel)
            && !LayoutWords().IsMatch(normalized)
            && !HistoryWords().IsMatch(normalized)
            && !DocumentsWords().IsMatch(normalized)
            && !CompareWords().IsMatch(normalized)
            && !BriefWords().IsMatch(normalized))
        {
            var parcelCode = NormalizeDigits(explicitParcel.Trim());
            return Route("search_parcels", new
            {
                query = parcelCode,
                district = (string?)null,
                developer = (string?)null,
                landuse = (string?)null,
                min_area_m2 = (double?)null,
                max_area_m2 = (double?)null,
                min_area_feddan = (double?)null,
                max_area_feddan = (double?)null,
                license_status = (string?)null,
                is_all_parcels = false
            }, "explicit_parcel");
        }

        // 4. Pure direct parcel lookup without secondary operations (e.g. "NAC-A-01", "قطعة NAC-B-03", "MU-20", "بيانات قطعة NAC-A-05")
        if (string.IsNullOrWhiteSpace(explicitParcel)
            && !LayoutWords().IsMatch(normalized)
            && !HistoryWords().IsMatch(normalized)
            && !DocumentsWords().IsMatch(normalized)
            && !CompareWords().IsMatch(normalized)
            && !BriefWords().IsMatch(normalized)
            && !AuditWords().IsMatch(normalized)
            && !OptimizeWords().IsMatch(normalized))
        {
            var codeMatch = ParcelCodePattern().Match(normalized);
            if (codeMatch.Success && normalized.Length <= 80 && !ComparisonJoinPattern().IsMatch(normalized))
            {
                return Route("search_parcels", new
                {
                    query = codeMatch.Value.Trim(),
                    district = (string?)null,
                    developer = (string?)null,
                    landuse = (string?)null,
                    min_area_m2 = (double?)null,
                    max_area_m2 = (double?)null,
                    min_area_feddan = (double?)null,
                    max_area_feddan = (double?)null,
                    license_status = (string?)null,
                    is_all_parcels = false
                }, "regex_parcel_lookup");
            }

            if (AllParcelsPattern().IsMatch(normalized) && !ExcelRequestPattern().IsMatch(normalized))
            {
                return Route("query_filtered_table", new
                {
                    filters = EmptyFilters(),
                    sort_by = "parcel_number",
                    sort_order = "asc",
                    page = 1,
                    page_size = 50
                }, "regex_all_parcels");
            }
        }

        return null;
    }

    public static string NormalizeDigits(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            sb.Append(ch switch
            {
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                _ => ch
            });
        }
        return sb.ToString();
    }

    private static FastPathRoute Route(string name, object payload, string reason)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        using var doc = JsonDocument.Parse(bytes);
        return new FastPathRoute(name, doc.RootElement.Clone(), reason);
    }

    private static object EmptyFilters() => new
    {
        district = (string?)null,
        developer = (string?)null,
        landuse = (string?)null,
        category = (string?)null,
        license_status = (string?)null,
        min_area_m2 = (double?)null,
        max_area_m2 = (double?)null,
        min_area_feddan = (double?)null,
        max_area_feddan = (double?)null,
        search = (string?)null
    };

    [GeneratedRegex(@"\b(?:NAC-[A-Z0-9]+-\d{1,3}|R[78]-[A-Z0-9-]+|CBD-[A-Z0-9-]+|CITY-[AB]-\d{1,2}|MU[\s-]?\d{1,3}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParcelCodePattern();

    [GeneratedRegex(@"(?:\blayout\b|قالب|لوحة|رسم هندسي|اسقاط|اسقط|أسقط)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LayoutWords();

    [GeneratedRegex(@"\b(?:history|timeline|geometry diff|audit|سجل|تاريخ|تعديلات|تعديلاتها|تغير)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HistoryWords();

    [GeneratedRegex(@"\b(?:documents|files|pdf|cad|dwg|dxf|shapefile|مستندات|ملفات|ملفاتها|عقد|رخصة)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DocumentsWords();

    [GeneratedRegex(@"\b(?:compare|comparison|قارن|مقارنة|مقابل|vs)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompareWords();

    [GeneratedRegex(@"\b(?:brief|executive summary|موجز|تقرير تنفيذي)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BriefWords();

    [GeneratedRegex(@"\b(?:quality|نواقص|جودة|تدقيق|مشاكل)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuditWords();

    [GeneratedRegex(@"\b(?:optimize|optimization|or-tools|خطة|تحسين|الطرح|محفظة)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OptimizeWords();

    [GeneratedRegex(@"(?:\bvs\b|\band\b|مع قطعة|وقطعة|و NAC|بـ)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ComparisonJoinPattern();

    [GeneratedRegex(@"^(?:(?:هات|اعرض|عايز|أظهر|show|list|get)\s+)?(?:all parcels|all lands|جميع الأراضي|كل الأراضي|كل القطع|كل قطع المحفظة|جميع قطع المحفظة|كشف كل القطع)(?:\s+(?:في جدول|في القائمة|in a? ?table))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AllParcelsPattern();

    [GeneratedRegex(@"(?:excel|xlsx|شيت إكسيل|اكسل)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExcelRequestPattern();
}
