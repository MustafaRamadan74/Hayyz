using System.Net.Http.Json;
using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Optimization.Services;

public sealed record OrSolveParams(
    string? District,
    double WRisk = 0.40,
    double WRelease = 0.35,
    double WService = 0.25,
    int MaxTrackingCapacity = 10,
    double AntiCannibalizationDist = 100.0,
    double ServiceRadiusMetres = 800.0,
    double MinServiceCoverageRatio = 0.0);

/// <summary>
/// Isolated HTTP client communicating exclusively with infra/or-engine (Google OR-Tools HiGHS/CP-SAT MILP solver).
/// Loads scoped parcel health metrics + residential demand clusters in EPSG:22992 and persists generated plans cleanly.
/// </summary>
public sealed class OrEngineClient(
    ACUDDbContext db,
    IHttpClientFactory httpFactory,
    IConfiguration config,
    ILogger<OrEngineClient> logger)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<AssistantOrPayload> OptimizeAsync(
        Guid actor,
        OrSolveParams input,
        CancellationToken token)
    {
        var canonDistrict = string.IsNullOrWhiteSpace(input.District) ? null : input.District.Trim();
        var parcels = await db.Database.SqlQuery<OrParcelRow>($"""
            SELECT hs.feature_id AS "FeatureId",
                   hs.parcel_number AS "ParcelNumber",
                   hs.district_name AS "District",
                   hs.category AS "Category",
                   hs.score AS "HealthScore",
                   hs.color_band AS "ColorBand",
                   hs.license_status AS "LicenseStatus",
                   hs.violation_status AS "ViolationStatus",
                   hs.area_sqm AS "AreaSqM",
                   hs.centroid_x AS "CentroidX",
                   hs.centroid_y AS "CentroidY",
                   hs.value_at_risk AS "ValueAtRisk",
                   hs.release_value AS "ReleaseValue"
            FROM gis.parcel_health_scores({actor}) hs
            WHERE ({canonDistrict}::text IS NULL OR catalog.normalize_ar(hs.district_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('district', {canonDistrict})) || '%')
            ORDER BY hs.parcel_number
            """).ToListAsync(token);

        // Residential demand clusters for MCLP 800m constraint: check gis.au_cluster first, else aggregate residential districts in EPSG:22992
        var clusters = await db.Database.SqlQuery<OrClusterRow>($"""
            SELECT c.feature_id::text AS "ClusterId",
                   coalesce(nullif(btrim(c.label), ''), 'Cluster-' || c."OBJECTID"::text) AS "Name",
                   public.ST_X(public.ST_Centroid(c.shape))::double precision AS "CentroidX",
                   public.ST_Y(public.ST_Centroid(c.shape))::double precision AS "CentroidY",
                   0 AS "Population"
            FROM catalog.feature_read c
            JOIN gis.feature_registry r USING (feature_id)
            WHERE NOT r.archived AND c.layer_id = 'au_cluster' AND c.shape IS NOT NULL
              AND docs.feature_has_grant(c.feature_id, {actor}, 'View')
            LIMIT 40
            """).ToListAsync(token);

        if (clusters.Count == 0)
        {
            clusters = await db.Database.SqlQuery<OrClusterRow>($"""
                SELECT 'dist-' || md5(hs.district_name) AS "ClusterId",
                       hs.district_name AS "Name",
                       avg(hs.centroid_x)::double precision AS "CentroidX",
                       avg(hs.centroid_y)::double precision AS "CentroidY",
                       coalesce(sum(greatest((p.attributes->>'density_of_people')::int, 0))::int, 0) AS "Population"
                FROM gis.parcel_health_scores({actor}) hs
                JOIN catalog.feature_read p USING (feature_id)
                WHERE hs.category = 'transacted' OR (p.attributes->>'landuse_type_id')::int IN (1, 2)
                GROUP BY hs.district_name
                ORDER BY hs.district_name
                """).ToListAsync(token);
        }

        // Resolve actor's primary View scope for saving operations.portfolio_plans
        var scopeId = await db.Database.SqlQuery<Guid?>($"""
            SELECT g.scope_id AS "Value"
            FROM auth.effective_grants g
            WHERE g.user_id = {actor} AND g.layer_id = 'cp_parcel' AND g.action = 'View'
            ORDER BY g.scope_id LIMIT 1
            """).SingleOrDefaultAsync(token)
            ?? throw new UnauthorizedAccessException("Actor lacks authorized land scope.");

        var requestBody = new
        {
            parcels,
            clusters,
            w_risk = input.WRisk,
            w_release = input.WRelease,
            w_service = input.WService,
            max_tracking_capacity = input.MaxTrackingCapacity,
            anti_cannibalization_dist = input.AntiCannibalizationDist,
            service_radius_m = input.ServiceRadiusMetres,
            min_service_coverage_ratio = input.MinServiceCoverageRatio,
            time_limit_ms = 4200
        };

        JsonElement rawSolverResult;
        var origin = config["ACUD:OrEngine:Origin"] ?? "http://127.0.0.1:8092";
        using var client = httpFactory.CreateClient("or-engine");
        client.BaseAddress ??= new Uri(origin, UriKind.Absolute);

        using var response = await client.PostAsJsonAsync("/solve", requestBody, JsonOpts, token);
        response.EnsureSuccessStatusCode();
        rawSolverResult = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOpts, token);

        var planId = Guid.NewGuid();
        var planEntity = new PortfolioPlanEntity
        {
            PlanId = planId,
            ScopeId = scopeId,
            CreatedBy = actor,
            ParamsJson = JsonSerializer.Serialize(input, JsonOpts),
            ResultJson = rawSolverResult.GetRawText(),
            Status = "draft",
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.PortfolioPlans.Add(planEntity);
        await db.SaveChangesAsync(token);

        logger.LogInformation("OR-Tools plan {PlanId} solved in {Ms}ms with status {Status}.",
            planId,
            rawSolverResult.TryGetProperty("solveTimeMs", out var ms) ? ms.GetInt32() : 0,
            rawSolverResult.TryGetProperty("status", out var st) ? st.GetString() : "UNKNOWN");

        return MapResultToPayload(planId, rawSolverResult);
    }

    public static AssistantOrPayload MapResultToPayload(Guid planId, JsonElement root)
    {
        var status = root.GetProperty("status").GetString()
            ?? throw new JsonException("Optimization response has no solver status.");
        var backend = root.TryGetProperty("solverBackend", out var b) ? b.GetString() ?? "HIGHS" : "HIGHS";
        var solveMs = root.TryGetProperty("solveTimeMs", out var ms) ? ms.GetInt32() : 0;
        var gap = root.TryGetProperty("optimalityGap", out var g) ? g.GetDouble() : 0.0;

        var weights = root.TryGetProperty("weights", out var w)
            ? JsonSerializer.Deserialize<Dictionary<string, double>>(w.GetRawText(), JsonOpts) ?? new Dictionary<string, double>()
            : new Dictionary<string, double>();

        var relaxed = root.TryGetProperty("relaxedConstraints", out var r)
            ? JsonSerializer.Deserialize<string[]>(r.GetRawText(), JsonOpts) ?? []
            : [];

        var sumEl = root.GetProperty("summary");
        var summary = new AssistantOrSummary(
            sumEl.GetProperty("trackedCount").GetInt32(),
            sumEl.GetProperty("releasedCount").GetInt32(),
            sumEl.GetProperty("serviceCount").GetInt32(),
            sumEl.GetProperty("holdCount").GetInt32(),
            sumEl.GetProperty("totalValueAtRiskAddressed").GetDouble(),
            sumEl.GetProperty("totalReleaseValue").GetDouble(),
            sumEl.GetProperty("totalReleasedAreaSqM").GetDouble(),
            sumEl.TryGetProperty("totalReleasedAreaFeddan", out var fed) ? fed.GetDouble() : Math.Round(sumEl.GetProperty("totalReleasedAreaSqM").GetDouble() / 4200.8335, 4),
            sumEl.GetProperty("populationCovered").GetInt32(),
            sumEl.GetProperty("clustersCoveredCount").GetInt32(),
            sumEl.GetProperty("clustersTotalCount").GetInt32(),
            sumEl.GetProperty("antiCannibalizationConflictsPrevented").GetInt32());

        var assignments = JsonSerializer.Deserialize<AssistantOrAssignment[]>(
            root.GetProperty("assignments").GetRawText(), JsonOpts) ?? [];

        var clusters = JsonSerializer.Deserialize<AssistantOrCluster[]>(
            root.GetProperty("coveredClusters").GetRawText(), JsonOpts) ?? [];

        return new AssistantOrPayload(planId, status, backend, solveMs, gap, weights, relaxed, summary, assignments, clusters);
    }

    private sealed record OrParcelRow(
        Guid FeatureId,
        string ParcelNumber,
        string District,
        string Category,
        int HealthScore,
        string ColorBand,
        int LicenseStatus,
        int ViolationStatus,
        double AreaSqM,
        double CentroidX,
        double CentroidY,
        double ValueAtRisk,
        double ReleaseValue);

    private sealed record OrClusterRow(
        string ClusterId,
        string Name,
        double CentroidX,
        double CentroidY,
        int Population);
}
