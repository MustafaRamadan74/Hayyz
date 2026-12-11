using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Optimization.Services;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record OptimizePortfolioInput(
    [StringLength(120)] string? District = null,
    [Range(0.0, 1.0)] double WRisk = 0.40,
    [Range(0.0, 1.0)] double WRelease = 0.35,
    [Range(0.0, 1.0)] double WService = 0.25,
    [Range(0, 500)] int MaxTrackingCapacity = 10,
    [Range(0.0, 10000.0)] double AntiCannibalizationDist = 100.0,
    [Range(50.0, 10000.0)] double ServiceRadiusMetres = 800.0,
    [Range(0.0, 1.0)] double MinServiceCoverageRatio = 0.0);

public sealed record UpdateFollowupInput(
    [RegularExpression("^(open|in_progress|resolved|closed)$")] string Status,
    [StringLength(1000)] string? Notes = null,
    DateOnly? TargetDate = null);

[ApiController]
[Route("api/v1/or")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OptimizationController(
    ACUDDbContext db,
    AccessCatalog access,
    OrEngineClient orEngine,
    WorkSignals signals,
    FollowupSyncWorker syncWorker) : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [HttpGet("health-scores")]
    public async Task<IActionResult> HealthScores(CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await HasViewOrAssistantAsync(actor, token)) return Forbid();
        var canSync = await access.AllowsAccountAdministrationAsync(actor, token);
        var canAdopt = canSync || await IsBoardMemberAsync(actor, token);

        var items = await db.Database.SqlQuery<HealthScoreDto>($"""
            SELECT hs.feature_id AS "FeatureId",
                   hs.parcel_number AS "ParcelNumber",
                   hs.district_name AS "District",
                   coalesce(hs.developer_name, 'غير مخصص') AS "Developer",
                   hs.landuse_label AS "LandUse",
                   hs.category AS "Category",
                   hs.score AS "Score",
                   hs.color_band AS "ColorBand",
                   hs.status_label_en AS "StatusLabelEn",
                   hs.status_label_ar AS "StatusLabelAr",
                   hs.area_sqm AS "AreaSqM",
                   hs.area_feddan AS "AreaFeddan",
                   hs.value_at_risk AS "ValueAtRisk",
                   hs.release_value AS "ReleaseValue"
            FROM gis.parcel_health_scores({actor}) hs
            ORDER BY hs.score ASC, hs.parcel_number ASC
            """).ToListAsync(token);

        return Ok(new
        {
            total = items.Count,
            bands = new
            {
                green = items.Count(i => i.ColorBand == "Green"),
                blue = items.Count(i => i.ColorBand == "Blue"),
                yellow = items.Count(i => i.ColorBand == "Yellow"),
                red = items.Count(i => i.ColorBand == "Red")
            },
            items,
            canAdopt,
            canSync
        });
    }

    [HttpGet("portfolio-plan")]
    public async Task<IActionResult> ListPlans(CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await HasViewOrAssistantAsync(actor, token)) return Forbid();

        var rows = await db.PortfolioPlans
            .AsNoTracking()
            .Where(p => p.CreatedBy == actor)
            .OrderByDescending(p => p.CreatedAt)
            .Take(20)
            .ToListAsync(token);

        var items = rows.Select(p =>
        {
            using var doc = JsonDocument.Parse(p.ResultJson);
            return new
            {
                p.PlanId,
                p.Status,
                p.CreatedAt,
                Params = JsonSerializer.Deserialize<JsonElement>(p.ParamsJson),
                Result = OrEngineClient.MapResultToPayload(p.PlanId, doc.RootElement)
            };
        }).ToList();

        return Ok(items);
    }

    [HttpPost("portfolio-plan/optimize")]
    public async Task<IActionResult> Optimize([FromBody] OptimizePortfolioInput input, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await HasViewOrAssistantAsync(actor, token)) return Forbid();

        var result = await orEngine.OptimizeAsync(
            actor,
            new OrSolveParams(
                input.District,
                input.WRisk,
                input.WRelease,
                input.WService,
                input.MaxTrackingCapacity,
                input.AntiCannibalizationDist,
                input.ServiceRadiusMetres,
                input.MinServiceCoverageRatio),
            token);

        return Ok(result);
    }

    [HttpPost("portfolio-plan/{id:guid}/adopt")]
    public async Task<IActionResult> Adopt(Guid id, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await HasViewOrAssistantAsync(actor, token)) return Forbid();
        if (!await IsBoardMemberAsync(actor, token) && !await access.AllowsAccountAdministrationAsync(actor, token)) return Forbid();

        var plan = await db.PortfolioPlans.SingleOrDefaultAsync(p => p.PlanId == id && p.CreatedBy == actor, token);
        if (plan is null) return NotFound();
        if (plan.Status == "archived") return Conflict(new { error = "Archived plans cannot be adopted." });

        using var doc = JsonDocument.Parse(plan.ResultJson);
        var payload = OrEngineClient.MapResultToPayload(plan.PlanId, doc.RootElement);

        var actions = payload.Assignments.Where(a => a.Action is "track" or "release" or "service").ToArray();
        if (actions.Length == 0 || payload.Status is not ("OPTIMAL" or "OPTIMAL_WITH_RELAXATION" or "FEASIBLE"))
            return Conflict(new { error = "A feasible plan with at least one action is required." });

        var features = actions.Select(a => a.FeatureId).Distinct().ToArray();
        var visibleCount = await db.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT feature_id)::int AS "Value" FROM gis.parcel_health_scores({actor})
            WHERE feature_id = ANY({features})
            """).SingleAsync(token);
        if (visibleCount != features.Length) return NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var adopted = await db.PortfolioPlans.Where(p => p.PlanId == id && p.CreatedBy == actor && p.Status == "draft")
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Status, "adopted"), token);
        var created = 0;
        if (adopted > 0)
        {
            var due = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(14));
            var existingFollowups = await db.ParcelFollowups.Where(f => f.PlanId == plan.PlanId).ToListAsync(token);
            if (existingFollowups.Count == 0)
            {
                foreach (var a in actions)
                {
                    db.ParcelFollowups.Add(new ParcelFollowupEntity
                    {
                        FollowupId = Guid.NewGuid(),
                        PlanId = plan.PlanId,
                        FeatureId = a.FeatureId,
                        ActionType = a.Action,
                        Status = "open",
                        TargetDate = due,
                        Notes = a.WhySelectedEn,
                        UpdatedAt = DateTimeOffset.UtcNow
                    });
                    created++;
                }
            }
            await db.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);

        if (adopted > 0)
        {
            await signals.NotifyActivityAsync(new(
                actor,
                "portfolio_plan_adopted",
                $"Portfolio OR Plan adopted ({payload.Summary.TrackedCount} Follow-up, {payload.Summary.ReleasedCount} Release, {payload.Summary.ServiceCount} Service)",
                $"تم اعتماد خطة إدارة المحفظة ({payload.Summary.TrackedCount} متابعة، {payload.Summary.ReleasedCount} طرح، {payload.Summary.ServiceCount} خدمات)",
                "/workspace/assistant",
                "cp_parcel",
                plan.ScopeId,
                null,
                null,
                nameof(AccessAction.ClaimTask)));
        }

        return Ok(new { planId = plan.PlanId, status = "adopted", followupsCreated = created });
    }

    [HttpGet("portfolio-plan/{id:guid}/compare/{otherId:guid}")]
    public async Task<IActionResult> ComparePlans(Guid id, Guid otherId, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await HasViewOrAssistantAsync(actor, token)) return Forbid();

        var planA = await db.PortfolioPlans.AsNoTracking().SingleOrDefaultAsync(p => p.PlanId == id && p.CreatedBy == actor, token);
        var planB = await db.PortfolioPlans.AsNoTracking().SingleOrDefaultAsync(p => p.PlanId == otherId && p.CreatedBy == actor, token);
        if (planA is null || planB is null) return NotFound();

        using var docA = JsonDocument.Parse(planA.ResultJson);
        using var docB = JsonDocument.Parse(planB.ResultJson);
        var a = OrEngineClient.MapResultToPayload(planA.PlanId, docA.RootElement);
        var b = OrEngineClient.MapResultToPayload(planB.PlanId, docB.RootElement);

        var bById = b.Assignments.ToDictionary(x => x.FeatureId);
        var diffs = a.Assignments
            .Where(x => bById.TryGetValue(x.FeatureId, out var bx) && bx.Action != x.Action)
            .Select(x => new
            {
                x.FeatureId,
                x.ParcelNumber,
                x.District,
                x.AreaSqM,
                actionA = x.Action,
                actionB = bById[x.FeatureId].Action
            })
            .ToArray();

        return Ok(new
        {
            scenarioA = a,
            scenarioB = b,
            deltas = new
            {
                trackedDelta = b.Summary.TrackedCount - a.Summary.TrackedCount,
                releasedDelta = b.Summary.ReleasedCount - a.Summary.ReleasedCount,
                serviceDelta = b.Summary.ServiceCount - a.Summary.ServiceCount,
                releasedAreaSqMDelta = Math.Round(b.Summary.TotalReleasedAreaSqM - a.Summary.TotalReleasedAreaSqM, 2),
                populationCoveredDelta = b.Summary.PopulationCovered - a.Summary.PopulationCovered,
                valueAtRiskDelta = Math.Round(b.Summary.TotalValueAtRiskAddressed - a.Summary.TotalValueAtRiskAddressed, 2)
            },
            actionChanges = diffs
        });
    }

    [HttpGet("followups")]
    public async Task<IActionResult> ListFollowups(
        [FromQuery] string? status = null,
        [FromQuery] string? actionType = null,
        CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await HasViewOrAssistantAsync(actor, token)) return Forbid();

        var stFilter = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToLowerInvariant();
        var actFilter = string.IsNullOrWhiteSpace(actionType) ? null : actionType.Trim().ToLowerInvariant();

        var rows = await db.Database.SqlQuery<FollowupViewRow>($"""
            SELECT pf.followup_id AS "FollowupId",
                   pf.plan_id AS "PlanId",
                   pf.feature_id AS "FeatureId",
                   hs.parcel_number AS "ParcelNumber",
                   hs.district_name AS "District",
                   hs.score AS "HealthScore",
                   hs.color_band AS "ColorBand",
                   pf.action_type AS "ActionType",
                   pf.status AS "Status",
                   pf.target_date AS "TargetDate",
                   pf.notes AS "Notes",
                   pf.updated_at AS "UpdatedAt"
            FROM operations.parcel_followups pf
            JOIN gis.parcel_health_scores({actor}) hs USING (feature_id)
            WHERE ({stFilter}::text IS NULL OR pf.status = {stFilter})
              AND ({actFilter}::text IS NULL OR pf.action_type = {actFilter})
            ORDER BY CASE pf.status WHEN 'open' THEN 0 WHEN 'in_progress' THEN 1 WHEN 'resolved' THEN 2 ELSE 3 END,
                     hs.score ASC,
                     pf.updated_at DESC
            LIMIT 250
            """).ToListAsync(token);

        return Ok(rows);
    }

    [HttpPatch("followups/{id:guid}")]
    public async Task<IActionResult> UpdateFollowup(Guid id, [FromBody] UpdateFollowupInput input, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await HasViewOrAssistantAsync(actor, token)) return Forbid();

        var entity = await db.ParcelFollowups.SingleOrDefaultAsync(f => f.FollowupId == id, token);
        if (entity is null) return NotFound();
        if (!await access.AllowsScopedFeatureAsync(actor, entity.FeatureId, AccessAction.View, token))
            return NotFound();
        var ownsPlan = await db.PortfolioPlans.AnyAsync(p => p.PlanId == entity.PlanId && p.CreatedBy == actor, token);
        if (!ownsPlan && !await access.AllowsScopedFeatureAsync(actor, entity.FeatureId, AccessAction.ClaimTask, token))
            return Forbid();

        entity.Status = input.Status;
        if (input.Notes is not null) entity.Notes = input.Notes.Trim();
        if (input.TargetDate is not null) entity.TargetDate = input.TargetDate;
        entity.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(token);
        return Ok(entity);
    }

    [HttpPost("followups/sync")]
    public async Task<IActionResult> TriggerFollowupSync(CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await access.AllowsAccountAdministrationAsync(actor, token)) return Forbid();

        var resolved = await syncWorker.SyncOnceAsync(token);
        return Ok(new { resolvedCount = resolved });
    }

    private async Task<bool> HasViewOrAssistantAsync(Guid actor, CancellationToken token)
    {
        var grants = await access.ListAsync(actor, token);
        return grants.Any(g => g.Action is nameof(AccessAction.UseAssistant) or nameof(AccessAction.View));
    }

    private Task<bool> IsBoardMemberAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM auth.user_roles ur JOIN auth.roles r ON r."Id" = ur."RoleId"
                WHERE ur."UserId" = {actor} AND r."Name" = 'Board Member'
            ) AS "Value"
            """).SingleAsync(token);

    private sealed record HealthScoreDto(
        Guid FeatureId,
        string ParcelNumber,
        string District,
        string Developer,
        string LandUse,
        string Category,
        int Score,
        string ColorBand,
        string StatusLabelEn,
        string StatusLabelAr,
        double AreaSqM,
        double AreaFeddan,
        double ValueAtRisk,
        double ReleaseValue);

    private sealed record FollowupViewRow(
        Guid FollowupId,
        Guid? PlanId,
        Guid FeatureId,
        string ParcelNumber,
        string District,
        int HealthScore,
        string ColorBand,
        string ActionType,
        string Status,
        DateOnly? TargetDate,
        string? Notes,
        DateTimeOffset UpdatedAt);
}
