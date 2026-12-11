using System.Text.Json;
using ACUD.Api.Assistant.Exporting;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;

namespace ACUD.Api.Assistant.Tools.Implementations;

/// <summary>
/// Deterministic Tool #6: Executes complex multi-filter parcel queries, stores query criteria in operations.assistant_exports
/// to generate a 24h exportToken, and returns server-paginated slice (50/page) + sticky Grand Totals + Streaming Excel / PDF links.
/// </summary>
public sealed class QueryFilteredTableTool(ExportTokenManager exporter) : IAssistantTool
{
    public string Name => "query_filtered_table";
    public string Description => "Query full or filtered parcel table with server pagination (50/page) and export token.";
    public JsonElement ParametersSchema => default;

    public async Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token)
    {
        var fEl = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("filters", out var fp) && fp.ValueKind == JsonValueKind.Object
            ? fp
            : default;

        var filters = new FilteredExportFilters(
            GetString(fEl, "district"),
            GetString(fEl, "developer"),
            GetString(fEl, "landuse"),
            GetString(fEl, "category"),
            GetString(fEl, "license_status"),
            GetDouble(fEl, "min_area_m2"),
            GetDouble(fEl, "max_area_m2"),
            GetDouble(fEl, "min_area_feddan"),
            GetDouble(fEl, "max_area_feddan"),
            GetString(fEl, "search"));

        var sortBy = GetString(args, "sort_by") ?? "parcel_number";
        var sortOrder = GetString(args, "sort_order") ?? "asc";
        var page = GetInt(args, "page") ?? 1;
        var pageSize = Math.Clamp(GetInt(args, "page_size") ?? 50, 1, 100);

        var (exportId, totalRows, totals) = await exporter.CreateTokenAsync(actor, Name, filters, sortBy, sortOrder, token);
        var tablePage = await exporter.ReadPageAsync(actor, exportId, page, pageSize, sortBy, sortOrder, null, token);

        var totalAreaSqM = Convert.ToDouble(totals.GetValueOrDefault("areaSqM") ?? 0d);
        var totalAreaFeddan = Convert.ToDouble(totals.GetValueOrDefault("areaFeddan") ?? 0d);

        var featureIds = (tablePage?.Rows ?? [])
            .Select(r => r.TryGetValue("featureId", out var v) && Guid.TryParse(v?.ToString(), out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .Take(50)
            .ToArray();

        var answerEn = totalRows == 0
            ? "No parcels matched the requested table filter criteria inside your authorized scope."
            : $"Prepared paginated table with **{totalRows}** parcel(s) totaling **{totalAreaSqM:N2} m²** (**{totalAreaFeddan:0.####} Feddan**). Export Token ready for instant Streaming Excel (.xlsx) & Chunked PDF.";
        var answerAr = totalRows == 0
            ? "لم تطابق أي قطع أراضٍ معايير التصفية المطلوبة في الجدول ضمن نطاق صلاحياتك."
            : $"تم تجهيز الجدول التفاعلي بإجمالي **{totalRows}** قطعة وبمساحة **{totalAreaSqM:N2} م²** (**{totalAreaFeddan:0.####} فدان**). يمكنك التصفح من الخادم أو التصدير الفوري إلى Excel و PDF.";

        return new ToolExecutionResult
        {
            Status = "Answered",
            ToolName = Name,
            Mode = "table",
            SummaryFacts = new { exportToken = exportId, totalRows, totalAreaSqM, totalAreaFeddan, page, pageSize },
            AnswerEn = answerEn,
            AnswerAr = answerAr,
            Kpis =
            [
                new("table_rows", "Total Filtered Parcels", "إجمالي الصفوف", totalRows.ToString(), $"Page {page} · {pageSize}/page", $"صفحة {page} · {pageSize} صف/صفحة", "red"),
                new("table_area", "Grand Total Area", "إجمالي المساحة", $"{totalAreaSqM:N0} m²", $"{totalAreaFeddan:0.##} Feddan (4200.8335)", $"{totalAreaFeddan:0.##} فدان", "ink")
            ],
            ExportToken = exportId,
            Table = tablePage,
            HighlightFeatureIds = featureIds,
            HighlightReasonEn = $"Highlighted {featureIds.Length} parcels from table results",
            HighlightReasonAr = $"تظليل {featureIds.Length} قطعة من نتائج الجدول",
            Followups =
            [
                new("Run Data Quality Audit", "فحص جودة بيانات المحفظة", "Run data quality audit across portfolio", "run_data_quality_audit", ExportToken: exportId),
                new("Run Portfolio OR Plan", "تحسين خطة المحفظة (OR)", "Optimize land portfolio with OR-Tools", "optimize_land_portfolio", ExportToken: exportId)
            ],
            ContextExportId = exportId,
            ContextDistrict = filters.District ?? context.ActiveDistrict
        };
    }

    private static string? GetString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static double? GetDouble(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
    private static int? GetInt(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i) ? i : null;
}
