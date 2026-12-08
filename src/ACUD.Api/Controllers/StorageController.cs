using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record RootOption(string RootId, string Label, string StorageMode);
public sealed record CopyIssue(Guid TicketId, Guid DocumentId, int VersionNo, string RootId,
    string RelativePath, string Status, int Attempts, string? LastError, DateTime? LastCheckedAt);
public sealed record CopyRetry([Required, StringLength(63)] string RootId, [Required, StringLength(1000)] string Reason);
public sealed record LegacyBackfillInput([Required, StringLength(63)] string RootId, [Required] bool? Confirm);

[ApiController]
[Route("api/v1/storage")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class StorageController(ACUDDbContext database, IntakeStorage storage, LegacyBackfill backfill,
    AccessCatalog access) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("legacy-backfill")]
    public async Task<ActionResult<BackfillEstimate>> Estimate([Required, StringLength(63)] string rootId, CancellationToken token) =>
        await CanManageAsync(token) ? await backfill.EstimateAsync(Actor,rootId,token) : Forbid();

    [HttpPost("legacy-backfill")]
    public async Task<IActionResult> Backfill(LegacyBackfillInput input, CancellationToken token)
    {
        if (input.Confirm!=true) return BadRequest();
        if (!await CanManageAsync(token)) return Forbid();
        return Ok(new { enqueued=await backfill.EnqueueAsync(Actor,input.RootId,token) });
    }

    private async Task<bool> CanManageAsync(CancellationToken token) =>
        (await access.ListAsync(Actor,token)).Any(grant=>grant.Action=="ManageUsers");

    [HttpGet("destinations")]
    public Task<List<RootOption>> Destinations(string layerId, Guid scopeId, CancellationToken token) =>
        database.Database.SqlQuery<RootOption>($"""
            SELECT r.root_id AS "RootId",r.label AS "Label",r.storage_mode AS "StorageMode"
            FROM docs.mirror_roots r WHERE r.enabled AND EXISTS (
                SELECT FROM auth.effective_grants g WHERE g.layer_id={layerId} AND g.scope_id={scopeId} AND g.user_id={Actor}
                AND g.action IN ('UploadDocument','UploadPlanningSource')
            ) AND EXISTS (
                SELECT FROM auth.effective_grants g WHERE g.layer_id={layerId} AND g.scope_id={scopeId} AND g.user_id={Actor}
                AND g.action='View'
            ) AND ((r.root_id='local-development' AND r.root_id={storage.DefaultRootId}) OR EXISTS (
                SELECT FROM docs.mirror_destinations d WHERE d.scope_id={scopeId} AND d.root_id=r.root_id
                    AND (d.user_id IS NULL OR d.user_id={Actor})
            ))
            ORDER BY r.label,r.root_id
            """).ToListAsync(token);

    [HttpGet("copy-issues")]
    public Task<List<CopyIssue>> Issues([FromQuery, Range(1,10000)] int page = 1, CancellationToken token = default) =>
        database.Database.SqlQuery<CopyIssue>($"""
            SELECT s.ticket_id AS "TicketId",c.document_id AS "DocumentId",c.version_no AS "VersionNo",c.root_id AS "RootId",
                c.relative_path AS "RelativePath",c.status AS "Status",c.attempts AS "Attempts",c.last_error AS "LastError",
                c.last_checked_at AS "LastCheckedAt"
            FROM docs.share_copies c JOIN operations.ticket_sources s USING (document_id,version_no)
            WHERE c.status IN ('Retrying','NeedsAttention','Missing','Changed','Conflict')
                AND operations.covers(s.ticket_id,{Actor},'ManageUsers')
            ORDER BY c.last_checked_at DESC,c.document_id,c.version_no LIMIT 40 OFFSET {(page-1)*40}
            """).ToListAsync(token);

    [HttpPost("copies/{documentId:guid}/{version:int:min(1)}/retry")]
    public async Task<IActionResult> Retry(Guid documentId, int version, CopyRetry input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var ticket = await database.Database.SqlQuery<Guid?>($"""
            SELECT ticket_id AS "Value" FROM operations.ticket_sources s
            WHERE s.document_id={documentId} AND s.version_no={version} AND operations.covers(s.ticket_id,{Actor},'ManageUsers')
            """).SingleOrDefaultAsync(token);
        if (ticket is not Guid id) return NotFound();
        var rows = await database.Database.ExecuteSqlAsync($"""
            UPDATE docs.share_copies SET status='Pending',attempts=0,next_attempt_at=clock_timestamp(),
                lease_token=NULL,lease_until=NULL,last_error=NULL
            WHERE document_id={documentId} AND version_no={version} AND root_id={input.RootId}
                AND operations.version_available(document_id,version_no)
                AND status IN ('Retrying','NeedsAttention','Missing','Changed','Conflict')
                AND (lease_until IS NULL OR lease_until<clock_timestamp())
            """,token);
        if (rows!=1) return Problem(statusCode:409,title:"The copy is healthy, currently leased, or uses another destination.");
        await database.Database.ExecuteSqlAsync($"""
            SELECT operations.append_event({id},{Actor},'MirrorRetry',jsonb_build_object(
                'documentId',{documentId},'versionNo',{version},'rootId',{input.RootId},'reason',{input.Reason.Trim()}))
            """,token);
        await transaction.CommitAsync(token);
        return NoContent();
    }
}
