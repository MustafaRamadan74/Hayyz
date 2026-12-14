using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Api.Controllers;

public sealed record RemovalSummary(Guid RequestId, string RequestedBy, DateTime RequestedAt,
    bool TechnicalApproved, string? Decision, string? DecisionReason, bool Archived, bool Restored);
public sealed record RemovalDecision([Required] bool? Approve, [Required, StringLength(2000)] string Reason);
public sealed record RemovalRestore([StringLength(2000)] string? Reason);
public sealed record ArchivedParcel(Guid RequestId, Guid FeatureId, string ParcelCode, string? District,
    double? AreaSqM, DateTime ArchivedAt, string Reason, DateTime? RestoredAt, string? RestoreReason);
public sealed record RequestFeatureRemoval([Required] Guid? FeatureId, [Required, StringLength(2000)] string Reason);
public sealed record FeatureRemovalSummary(
    Guid RemovalId,
    Guid FeatureId,
    string ParcelLabel,
    string LayerId,
    Guid? ScopeId,
    string RequestedBy,
    Guid RequestedById,
    DateTime RequestedAt,
    string Reason,
    string Status,
    string? DecisionReason,
    DateTime? DecidedAt);

[ApiController]
[Route("api/v1/admin/removals")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RemovalController(ACUDDbContext database, AccessCatalog access, WorkSignals signals,
    MapTileCache tileCache) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public Task<List<RemovalSummary>> List([FromQuery, Range(1, 10000)] int page = 1, CancellationToken token = default) =>
        database.Database.SqlQuery<RemovalSummary>($"""
            SELECT r.request_id AS "RequestId",u."UserName" AS "RequestedBy",r.requested_at AS "RequestedAt",
                (r.technical_by IS NOT NULL) AS "TechnicalApproved",r.decision AS "Decision",r.decision_reason AS "DecisionReason",
                (r.archived_at IS NOT NULL) AS "Archived",(r.restored_at IS NOT NULL) AS "Restored"
            FROM operations.removals r JOIN auth.users u ON u."Id"=r.requested_by
            WHERE operations.can_administer_removal(r.request_id,{Actor})
            ORDER BY r.requested_at DESC,r.request_id LIMIT 30 OFFSET {(page - 1) * 30}
            """).ToListAsync(token);

    [HttpPost("{id:guid}/decision")]
    public async Task<IActionResult> Decide(Guid id, RemovalDecision input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        if (!await VisibleAsync(id, token)) return NotFound();
        return await database.Database.SqlQuery<bool>($"""
            SELECT operations.record_removal_decision({id},{Actor},{input.Approve == true},{input.Reason.Trim()}) AS "Value"
            """).SingleAsync(token) ? NoContent() : Problem(statusCode: 409, title: "A second authorized account must decide the current plan.");
    }

    [HttpGet("parcels")]
    public Task<List<ArchivedParcel>> Parcels([FromQuery] bool restored, CancellationToken token) =>
        database.Database.SqlQuery<ArchivedParcel>($"""
            SELECT request_id AS "RequestId",feature_id AS "FeatureId",parcel_code AS "ParcelCode",
                district AS "District",area_sqm AS "AreaSqM",archived_at AS "ArchivedAt",reason AS "Reason",
                restored_at AS "RestoredAt",restore_reason AS "RestoreReason"
            FROM operations.archived_parcels({Actor},{restored})
            """).ToListAsync(token);

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id, RemovalRestore input, CancellationToken token)
    {
        var reason = string.IsNullOrWhiteSpace(input.Reason) ? "Parcel restored by an administrator." : input.Reason.Trim();
        bool applied;
        Guid? featureId = null;
        if (await VisibleAsync(id, token))
        {
            applied = await database.Database.SqlQuery<bool>($"""
                SELECT operations.restore_removal({id},{Actor},{reason}) AS "Value"
                """).SingleAsync(token);
        }
        else
        {
            featureId = await database.Database.SqlQuery<Guid?>($"""
                SELECT fr.feature_id AS "Value" FROM operations.feature_removal_requests fr
                WHERE fr.removal_id={id} AND EXISTS (
                  SELECT FROM auth.effective_grants g WHERE g.user_id={Actor} AND g.layer_id=fr.layer_id
                    AND (fr.scope_id IS NULL OR g.scope_id=fr.scope_id) AND g.action='DecideRemoval'
                )
                """).SingleOrDefaultAsync(token);
            if (featureId is null) return NotFound();
            applied = await database.Database.SqlQuery<bool>($"""
                SELECT operations.restore_direct_removal({id},{Actor},{reason}) AS "Value"
                """).SingleAsync(token);
        }
        if (!applied) return Problem(statusCode: 409, title: "Restoration conflicts with the current version or requires a GIS correction.");
        tileCache.Clear();
        await signals.MapUpdatedAsync(featureId: featureId);
        return NoContent();
    }

    [HttpPost("request")]
    public async Task<IActionResult> RequestDirect(RequestFeatureRemoval input, CancellationToken token)
    {
        if (input.FeatureId is not Guid featureId || featureId == Guid.Empty || string.IsNullOrWhiteSpace(input.Reason))
            return BadRequest();
        var roleNames = await database.Database.SqlQuery<string>($"""
            SELECT r."Name" AS "Value"
            FROM auth.user_roles ur
            JOIN auth.roles r ON r."Id" = ur."RoleId"
            WHERE ur."UserId" = {Actor}
            """).ToListAsync(token);
        if (roleNames.Any(r => r == "Administrative Officer") && roleNames.All(r => r == "Administrative Officer"))
            return Forbid();
        try
        {
            var removalId = await database.Database.SqlQuery<Guid?>($"""
                SELECT operations.request_direct_removal({featureId}, {Actor}, {input.Reason.Trim()}) AS "Value"
                """).SingleAsync(token);
            if (removalId is not Guid createdId) return NotFound();

            var label = await database.Database.SqlQuery<string?>($"""
                SELECT coalesce(nullif(label, ''), "OBJECTID"::text) AS "Value"
                FROM catalog.feature_read WHERE feature_id = {featureId}
                """).SingleOrDefaultAsync(token) ?? featureId.ToString("N")[..8];

            await signals.NotifyActivityAsync(new(Actor, "removal_requested",
                $"Removal approval requested for parcel {label}",
                $"طلب موافقة حذف للقطعة {label}",
                $"/workspace/admin?tab=removals&removal={createdId}", null, null, null, null, nameof(AccessAction.DecideRemoval)));

            return StatusCode(StatusCodes.Status201Created, new { removalId = createdId, featureId, status = "pending" });
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return Forbid();
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.UniqueViolation)
        {
            return Problem(statusCode: 409, title: "A removal request is already pending for this parcel.");
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Direct removal request workflow is pending database migration.");
        }
    }

    [HttpGet("feature-requests")]
    public async Task<ActionResult<List<FeatureRemovalSummary>>> ListDirect(
        [FromQuery, Range(1, 10000)] int page = 1,
        [FromQuery] Guid? removal = null,
        CancellationToken token = default)
    {
        var grants = await access.ListAsync(Actor, token);
        var isAdminDecider = grants.Any(g => g.Action == nameof(AccessAction.DecideRemoval));
        try
        {
            return await database.Database.SqlQuery<FeatureRemovalSummary>($"""
                SELECT fr.removal_id AS "RemovalId", fr.feature_id AS "FeatureId",
                    coalesce(nullif(cr.label, ''), r.object_id::text) AS "ParcelLabel",
                    fr.layer_id AS "LayerId", fr.scope_id AS "ScopeId",
                    u."UserName" AS "RequestedBy", fr.requested_by AS "RequestedById",
                    fr.requested_at AS "RequestedAt", fr.reason AS "Reason", fr.status AS "Status",
                    fr.decision_reason AS "DecisionReason", fr.decided_at AS "DecidedAt"
                FROM operations.feature_removal_requests fr
                JOIN auth.users u ON u."Id" = fr.requested_by
                JOIN gis.feature_registry r USING (feature_id)
                LEFT JOIN catalog.feature_read cr USING (feature_id)
                WHERE ({isAdminDecider} OR fr.requested_by = {Actor})
                  AND ({removal}::uuid IS NULL OR fr.removal_id={removal})
                ORDER BY CASE WHEN fr.status = 'pending' THEN 0 ELSE 1 END, fr.requested_at DESC
                LIMIT 30 OFFSET {(page - 1) * 30}
                """).ToListAsync(token);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            return new List<FeatureRemovalSummary>();
        }
    }

    [HttpPost("feature-requests/{id:guid}/decision")]
    public async Task<IActionResult> DecideDirect(Guid id, RemovalDecision input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        var grants = await access.ListAsync(Actor, token);
        if (!grants.Any(g => g.Action == nameof(AccessAction.DecideRemoval)))
            return Forbid();

        var existing = await database.Database.SqlQuery<FeatureRemovalMeta?>($"""
            SELECT fr.feature_id AS "FeatureId", fr.requested_by AS "RequestedBy",
                   coalesce(nullif(cr.label, ''), r.object_id::text) AS "Label"
            FROM operations.feature_removal_requests fr
            JOIN gis.feature_registry r USING (feature_id)
            LEFT JOIN catalog.feature_read cr USING (feature_id)
            WHERE fr.removal_id = {id}
            """).SingleOrDefaultAsync(token);
        if (existing is null) return NotFound();

        var approved = input.Approve == true;
        var applied = await database.Database.SqlQuery<bool>($"""
            SELECT operations.decide_direct_removal({id}, {Actor}, {approved}, {input.Reason.Trim()}) AS "Value"
            """).SingleAsync(token);
        if (!applied)
            return Problem(statusCode: 409, title: "This removal request was already decided or the parcel version changed.");

        if (approved)
        {
            tileCache.Clear();
            await signals.MapUpdatedAsync(featureId: existing.FeatureId);
        }
        await signals.NotifyActivityAsync(new(Actor, approved ? "removal_approved" : "removal_rejected",
            approved ? $"Parcel removal approved: {existing.Label}" : $"Parcel removal rejected: {existing.Label}",
            approved ? $"تمت الموافقة على حذف وأرشفة القطعة: {existing.Label}" : $"تم رفض طلب حذف القطعة: {existing.Label}",
            $"/workspace/admin?tab=removals&removal={id}",
            null, null, existing.FeatureId, existing.RequestedBy));

        return NoContent();
    }

    private Task<bool> VisibleAsync(Guid id, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT operations.can_administer_removal({id},{Actor}) AS "Value"
            """).SingleAsync(token);

    private sealed record FeatureRemovalMeta(Guid FeatureId, Guid RequestedBy, string Label);
}
