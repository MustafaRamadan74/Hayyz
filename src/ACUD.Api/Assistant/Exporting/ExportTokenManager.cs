using System.Data;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Api.Assistant.Exporting;

public sealed record FilteredExportFilters(
    string? District,
    string? Developer,
    string? Landuse,
    string? Category,
    string? LicenseStatus,
    double? MinAreaSqM,
    double? MaxAreaSqM,
    double? MinAreaFeddan,
    double? MaxAreaFeddan,
    string? Search);

/// <summary>
/// Manages persistent export query specifications (operations.assistant_exports with 24h TTL),
/// server-side 50/page table reads, sticky grand totals, and unbounded Npgsql async row streaming.
/// </summary>
public sealed class ExportTokenManager(ACUDDbContext db)
{
    public const double FeddanFactor = 4200.8335;

    public static readonly AssistantTableColumn[] ParcelColumns =
    [
        new("parcelNumber", "Parcel Code", "رقم القطعة", false),
        new("district", "District", "الحي", false),
        new("developer", "Developer", "المطور", false),
        new("landUse", "Land Use", "استخدام الأرض", false),
        new("category", "Category", "التصنيف", false),
        new("areaSqM", "Area (m²)", "المساحة (م²)", true),
        new("areaFeddan", "Area (Feddan)", "المساحة (فدان)", true),
        new("licenseStatusLabel", "License Status", "حالة الترخيص", false),
        new("healthScore", "Health Score", "مؤشر الصحة", true),
        new("colorBand", "Status Band", "النطاق اللوني", false)
    ];

    public async Task<(Guid ExportId, long TotalRows, Dictionary<string, object?> GrandTotals, Guid[] FeatureIds)> CreateTokenAsync(
        Guid actor,
        string toolName,
        FilteredExportFilters filters,
        string? sortBy,
        string? sortOrder,
        CancellationToken token)
    {
        var (totals, featureIds) = await ComputeGrandTotalsAsync(actor, filters, token);
        var queryPayload = JsonSerializer.Serialize(new
        {
            filters,
            sortBy = NormalizeSortBy(sortBy),
            sortOrder = NormalizeSortOrder(sortOrder)
        });
        var summaryPayload = JsonSerializer.Serialize(totals);

        var entity = new AssistantExportEntity
        {
            ExportId = Guid.NewGuid(),
            UserId = actor,
            ToolName = toolName,
            QueryParams = queryPayload,
            SummarySnapshot = summaryPayload,
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24)
        };
        db.AssistantExports.Add(entity);
        await db.SaveChangesAsync(token);

        var totalRows = Convert.ToInt64(totals["totalRows"] ?? 0L);
        return (entity.ExportId, totalRows, totals, featureIds);
    }

    public async Task<AssistantExportEntity?> LoadOwnedTokenAsync(Guid exportId, Guid actor, CancellationToken token) =>
        await db.AssistantExports
            .AsNoTracking()
            .Where(e => e.ExportId == exportId && e.UserId == actor && e.ExpiresAt > DateTimeOffset.UtcNow)
            .SingleOrDefaultAsync(token);

    public async Task<AssistantTablePreview?> ReadPageAsync(
        Guid actor,
        Guid exportId,
        int page,
        int pageSize,
        string? sortBy,
        string? sortOrder,
        string? quickFilter,
        CancellationToken token)
    {
        var export = await LoadOwnedTokenAsync(exportId, actor, token);
        if (export is null) return null;

        var parsed = ParseFilters(export.QueryParams);
        var effectiveFilters = string.IsNullOrWhiteSpace(quickFilter)
            ? parsed.Filters
            : parsed.Filters with { Search = quickFilter.Trim() };
        var effSort = NormalizeSortBy(string.IsNullOrWhiteSpace(sortBy) ? parsed.SortBy : sortBy);
        var effDir = NormalizeSortOrder(string.IsNullOrWhiteSpace(sortOrder) ? parsed.SortOrder : sortOrder);

        var clampedPage = Math.Max(1, page);
        var clampedSize = Math.Clamp(pageSize, 1, 200);
        var offset = (clampedPage - 1) * clampedSize;

        var rows = new List<Dictionary<string, object?>>(clampedSize);
        var totals = string.IsNullOrWhiteSpace(quickFilter)
            ? JsonSerializer.Deserialize<Dictionary<string, object?>>(export.SummarySnapshot) ?? new Dictionary<string, object?>()
            : (await ComputeGrandTotalsAsync(actor, effectiveFilters, token, includeFeatures: false)).Totals;

        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(token);

        var orderSql = BuildOrderClause(effSort, effDir);
        await using var cmd = new NpgsqlCommand($"""
            WITH f AS (
                SELECT hs.feature_id, hs.parcel_number, hs.district_name, coalesce(hs.developer_name, 'غير مخصص') AS developer_name,
                       hs.landuse_label, hs.category, hs.area_sqm, hs.area_feddan,
                       hs.license_status, hs.score, hs.color_band
                FROM gis.parcel_health_scores(@actor) hs
                WHERE (@dist IS NULL OR catalog.normalize_ar(hs.district_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('district', @dist)) || '%')
                  AND (@dev IS NULL OR catalog.normalize_ar(hs.developer_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('developer', @dev)) || '%')
                  AND (@lu IS NULL OR catalog.normalize_ar(hs.landuse_label) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('landuse', @lu)) || '%')
                  AND (@cat IS NULL OR hs.category = @cat)
                  AND (@min_m2 IS NULL OR hs.area_sqm >= @min_m2)
                  AND (@max_m2 IS NULL OR hs.area_sqm <= @max_m2)
                  AND (@min_fed IS NULL OR hs.area_feddan >= @min_fed)
                  AND (@max_fed IS NULL OR hs.area_feddan <= @max_fed)
                  AND (@lic IS NULL OR (
                      CASE
                          WHEN catalog.normalize_ar(@lic) IN ('1','licensed','مرخص','مرخصه','ساري') THEN hs.license_status IN (1,3)
                          WHEN catalog.normalize_ar(@lic) IN ('2','pending','معلق') THEN hs.license_status = 2
                          WHEN catalog.normalize_ar(@lic) IN ('0','unlicensed','غير مرخص','غير مرخصه','بدون ترخيص') THEN hs.license_status NOT IN (1,3)
                          ELSE true
                      END
                  ))
                  AND (@search IS NULL OR (
                      catalog.normalize_ar(hs.parcel_number) LIKE '%' || catalog.normalize_ar(@search) || '%'
                      OR catalog.normalize_ar(hs.district_name) LIKE '%' || catalog.normalize_ar(@search) || '%'
                      OR catalog.normalize_ar(hs.developer_name) LIKE '%' || catalog.normalize_ar(@search) || '%'
                      OR catalog.normalize_ar(hs.landuse_label) LIKE '%' || catalog.normalize_ar(@search) || '%'
                  ))
            )
            SELECT feature_id, parcel_number, district_name, developer_name, landuse_label, category,
                   area_sqm, area_feddan, license_status, score, color_band
            FROM f
            {orderSql}
            LIMIT @lim OFFSET @off
            """, conn);

        BindFilterParams(cmd, actor, effectiveFilters);
        cmd.Parameters.AddWithValue("lim", clampedSize);
        cmd.Parameters.AddWithValue("off", offset);

        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add(ReadRow(reader));
        }

        var totalRows = totals.TryGetValue("totalRows", out var trObj) && trObj is not null
            ? Convert.ToInt64(trObj is JsonElement je ? je.GetInt64() : trObj)
            : rows.Count;

        return new AssistantTablePreview(exportId, totalRows, clampedPage, clampedSize, ParcelColumns, rows, NormalizeTotalsForJson(totals));
    }

    public async IAsyncEnumerable<Dictionary<string, object?>> StreamAllRowsAsync(
        Guid actor,
        Guid exportId,
        [EnumeratorCancellation] CancellationToken token)
    {
        var export = await LoadOwnedTokenAsync(exportId, actor, token);
        if (export is null) yield break;

        var parsed = ParseFilters(export.QueryParams);
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(token);

        var orderSql = BuildOrderClause(parsed.SortBy, parsed.SortOrder);
        await using var cmd = new NpgsqlCommand($"""
            WITH f AS (
                SELECT hs.feature_id, hs.parcel_number, hs.district_name, coalesce(hs.developer_name, 'غير مخصص') AS developer_name,
                       hs.landuse_label, hs.category, hs.area_sqm, hs.area_feddan,
                       hs.license_status, hs.score, hs.color_band
                FROM gis.parcel_health_scores(@actor) hs
                WHERE (@dist IS NULL OR catalog.normalize_ar(hs.district_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('district', @dist)) || '%')
                  AND (@dev IS NULL OR catalog.normalize_ar(hs.developer_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('developer', @dev)) || '%')
                  AND (@lu IS NULL OR catalog.normalize_ar(hs.landuse_label) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('landuse', @lu)) || '%')
                  AND (@cat IS NULL OR hs.category = @cat)
                  AND (@min_m2 IS NULL OR hs.area_sqm >= @min_m2)
                  AND (@max_m2 IS NULL OR hs.area_sqm <= @max_m2)
                  AND (@min_fed IS NULL OR hs.area_feddan >= @min_fed)
                  AND (@max_fed IS NULL OR hs.area_feddan <= @max_fed)
                  AND (@lic IS NULL OR (
                      CASE
                          WHEN catalog.normalize_ar(@lic) IN ('1','licensed','مرخص','مرخصه','ساري') THEN hs.license_status IN (1,3)
                          WHEN catalog.normalize_ar(@lic) IN ('2','pending','معلق') THEN hs.license_status = 2
                          WHEN catalog.normalize_ar(@lic) IN ('0','unlicensed','غير مرخص','غير مرخصه','بدون ترخيص') THEN hs.license_status NOT IN (1,3)
                          ELSE true
                      END
                  ))
                  AND (@search IS NULL OR (
                      catalog.normalize_ar(hs.parcel_number) LIKE '%' || catalog.normalize_ar(@search) || '%'
                      OR catalog.normalize_ar(hs.district_name) LIKE '%' || catalog.normalize_ar(@search) || '%'
                      OR catalog.normalize_ar(hs.developer_name) LIKE '%' || catalog.normalize_ar(@search) || '%'
                      OR catalog.normalize_ar(hs.landuse_label) LIKE '%' || catalog.normalize_ar(@search) || '%'
                  ))
            )
            SELECT feature_id, parcel_number, district_name, developer_name, landuse_label, category,
                   area_sqm, area_feddan, license_status, score, color_band
            FROM f
            {orderSql}
            """, conn);

        BindFilterParams(cmd, actor, parsed.Filters);

        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token);
        while (await reader.ReadAsync(token))
        {
            yield return ReadRow(reader);
        }
    }

    private async Task<(Dictionary<string, object?> Totals, Guid[] FeatureIds)> ComputeGrandTotalsAsync(
        Guid actor, FilteredExportFilters filters, CancellationToken token, bool includeFeatures = true)
    {
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(token);

        await using var cmd = new NpgsqlCommand("""
            SELECT count(*)::bigint AS total_rows,
                   coalesce(round(sum(hs.area_sqm)::numeric, 2), 0)::double precision AS total_area_sqm,
                   coalesce(round((sum(hs.area_sqm) / 4200.8335)::numeric, 4), 0)::double precision AS total_area_feddan,
                   coalesce(round(avg(hs.score)::numeric, 1), 0)::double precision AS avg_health_score,
                   coalesce(array_agg(hs.feature_id ORDER BY hs.feature_id) FILTER (WHERE @include_features), ARRAY[]::uuid[])
            FROM gis.parcel_health_scores(@actor) hs
            WHERE (@dist IS NULL OR catalog.normalize_ar(hs.district_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('district', @dist)) || '%')
              AND (@dev IS NULL OR catalog.normalize_ar(hs.developer_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('developer', @dev)) || '%')
              AND (@lu IS NULL OR catalog.normalize_ar(hs.landuse_label) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('landuse', @lu)) || '%')
              AND (@cat IS NULL OR hs.category = @cat)
              AND (@min_m2 IS NULL OR hs.area_sqm >= @min_m2)
              AND (@max_m2 IS NULL OR hs.area_sqm <= @max_m2)
              AND (@min_fed IS NULL OR hs.area_feddan >= @min_fed)
              AND (@max_fed IS NULL OR hs.area_feddan <= @max_fed)
              AND (@lic IS NULL OR (
                  CASE
                      WHEN catalog.normalize_ar(@lic) IN ('1','licensed','مرخص','مرخصه','ساري') THEN hs.license_status IN (1,3)
                      WHEN catalog.normalize_ar(@lic) IN ('2','pending','معلق') THEN hs.license_status = 2
                      WHEN catalog.normalize_ar(@lic) IN ('0','unlicensed','غير مرخص','غير مرخصه','بدون ترخيص') THEN hs.license_status NOT IN (1,3)
                      ELSE true
                  END
              ))
              AND (@search IS NULL OR (
                  catalog.normalize_ar(hs.parcel_number) LIKE '%' || catalog.normalize_ar(@search) || '%'
                  OR catalog.normalize_ar(hs.district_name) LIKE '%' || catalog.normalize_ar(@search) || '%'
                  OR catalog.normalize_ar(hs.developer_name) LIKE '%' || catalog.normalize_ar(@search) || '%'
                  OR catalog.normalize_ar(hs.landuse_label) LIKE '%' || catalog.normalize_ar(@search) || '%'
              ))
            """, conn);

        BindFilterParams(cmd, actor, filters);
        cmd.Parameters.AddWithValue("include_features", includeFeatures);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return (new Dictionary<string, object?> { ["totalRows"] = 0L, ["areaSqM"] = 0d, ["areaFeddan"] = 0d }, []);
        }

        return (new Dictionary<string, object?>
        {
            ["totalRows"] = reader.GetInt64(0),
            ["areaSqM"] = reader.GetDouble(1),
            ["areaFeddan"] = reader.GetDouble(2),
            ["healthScore"] = reader.GetDouble(3)
        }, reader.GetFieldValue<Guid[]>(4));
    }

    private static Dictionary<string, object?> ReadRow(NpgsqlDataReader r)
    {
        var row = new Dictionary<string, object?>
        {
            ["featureId"] = r.GetGuid(0).ToString("D"),
            ["parcelNumber"] = r.GetString(1),
            ["district"] = r.GetString(2),
            ["developer"] = r.GetString(3),
            ["landUse"] = r.GetString(4),
            ["category"] = r.GetString(5),
            ["areaSqM"] = r.GetDouble(6),
            ["areaFeddan"] = r.GetDouble(7)
        };
        var licenseCode = r.GetInt32(8);
        row["licenseStatusLabel"] = licenseCode switch
        {
            1 => "Licensed (1)",
            2 => "Pending (2)",
            3 => "Renewed (3)",
            _ => "Unlicensed (0)"
        };
        row["healthScore"] = r.GetInt32(9);
        row["colorBand"] = r.GetString(10);
        return row;
    }

    private static void BindFilterParams(NpgsqlCommand cmd, Guid actor, FilteredExportFilters f)
    {
        cmd.Parameters.AddWithValue("actor", actor);
        cmd.Parameters.Add(new NpgsqlParameter("dist", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)NullIfBlank(f.District) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("dev", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)NullIfBlank(f.Developer) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("lu", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)NullIfBlank(f.Landuse) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("cat", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)NullIfBlank(f.Category) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("lic", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)NullIfBlank(f.LicenseStatus) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("min_m2", NpgsqlTypes.NpgsqlDbType.Double) { Value = (object?)f.MinAreaSqM ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("max_m2", NpgsqlTypes.NpgsqlDbType.Double) { Value = (object?)f.MaxAreaSqM ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("min_fed", NpgsqlTypes.NpgsqlDbType.Double) { Value = (object?)f.MinAreaFeddan ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("max_fed", NpgsqlTypes.NpgsqlDbType.Double) { Value = (object?)f.MaxAreaFeddan ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)NullIfBlank(f.Search) ?? DBNull.Value });
    }

    private static (FilteredExportFilters Filters, string SortBy, string SortOrder) ParseFilters(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var fEl = root.TryGetProperty("filters", out var fp) ? fp : default;
            static string? Str(JsonElement e, string p) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            static double? Num(JsonElement e, string p) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) ? n : null;
            var filters = new FilteredExportFilters(
                Str(fEl, "district"), Str(fEl, "developer"), Str(fEl, "landuse"), Str(fEl, "category"),
                Str(fEl, "licenseStatus") ?? Str(fEl, "license_status"),
                Num(fEl, "minAreaSqM") ?? Num(fEl, "min_area_m2"),
                Num(fEl, "maxAreaSqM") ?? Num(fEl, "max_area_m2"),
                Num(fEl, "minAreaFeddan") ?? Num(fEl, "min_area_feddan"),
                Num(fEl, "maxAreaFeddan") ?? Num(fEl, "max_area_feddan"),
                Str(fEl, "search"));
            return (filters, NormalizeSortBy(Str(root, "sortBy")), NormalizeSortOrder(Str(root, "sortOrder")));
        }
        catch
        {
            return (new FilteredExportFilters(null, null, null, null, null, null, null, null, null, null), "parcel_number", "asc");
        }
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string NormalizeSortBy(string? sort) => sort?.Trim().ToLowerInvariant() switch
    {
        "area_sqm" or "areasqm" => "area_sqm",
        "area_feddan" or "areafeddan" => "area_feddan",
        "district" or "district_name" => "district_name",
        "developer" or "developer_name" => "developer_name",
        "health_score" or "healthscore" or "score" => "score",
        _ => "parcel_number"
    };

    private static string NormalizeSortOrder(string? order) =>
        string.Equals(order?.Trim(), "desc", StringComparison.OrdinalIgnoreCase) ? "desc" : "asc";

    private static string BuildOrderClause(string sortBy, string sortOrder)
    {
        var dir = sortOrder == "desc" ? "DESC" : "ASC";
        return sortBy switch
        {
            "area_sqm" => $"ORDER BY area_sqm {dir}, parcel_number ASC",
            "area_feddan" => $"ORDER BY area_feddan {dir}, parcel_number ASC",
            "district_name" => $"ORDER BY district_name {dir}, parcel_number ASC",
            "developer_name" => $"ORDER BY developer_name {dir}, parcel_number ASC",
            "score" => $"ORDER BY score {dir}, parcel_number ASC",
            _ => $"ORDER BY length(parcel_number) {dir}, parcel_number {dir}"
        };
    }

    private static Dictionary<string, object?> NormalizeTotalsForJson(Dictionary<string, object?> raw)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var (k, v) in raw)
        {
            if (v is JsonElement je)
            {
                dict[k] = je.ValueKind switch
                {
                    JsonValueKind.Number when je.TryGetInt64(out var l) => l,
                    JsonValueKind.Number when je.TryGetDouble(out var d) => d,
                    JsonValueKind.String => je.GetString(),
                    _ => je.ToString()
                };
            }
            else dict[k] = v;
        }
        return dict;
    }
}
