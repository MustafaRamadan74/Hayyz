using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Api.Controllers;

public sealed record DocumentRemovalInput([Range(1,int.MaxValue)] int? VersionNo,
    [Range(1,int.MaxValue)] int ExpectedVersion,[Required,StringLength(4000)] string Reason);
public sealed record DocumentDecisionInput([Required] bool? Approve,[Required,StringLength(4000)] string Reason);
public sealed record DocumentRestoreInput([Required,StringLength(4000)] string Reason);
public sealed record DocumentRemovalRow(Guid RemovalId,Guid DocumentId,int? VersionNo,string Title,string RequestedBy,
    string RequestReason,string? Decision,string? DecisionReason,bool Restored,string ExternalStatus);

[ApiController]
[Route("api/v1/document-removals")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class DocumentRemovalController(ACUDDbContext database, WorkSignals signals) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpPost("documents/{documentId:guid}")]
    public async Task<IActionResult> RequestRemoval(Guid documentId,DocumentRemovalInput input,CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        try
        {
            var id = await database.Database.SqlQuery<Guid?>($"""
                SELECT operations.request_document_removal({documentId},{input.VersionNo},{input.ExpectedVersion},
                    {Actor},{input.Reason.Trim()}) AS "Value"
                """).SingleAsync(token);
            if (id is not Guid requestId) return NotFound();
            await signals.NotifyActivityAsync(new(Actor, "document_removal_requested",
                "Document removal request submitted for approval",
                "تم تقديم طلب إزالة مستند للمراجعة والاعتماد",
                "/workspace/admin?tab=removals", "cp_parcel", null, null, null, nameof(AccessAction.DecideRemoval)));
            return StatusCode(201, new { removalId = requestId });
        }
        catch (PostgresException error) when (error.SqlState==PostgresErrorCodes.SerializationFailure)
        {
            return Problem(statusCode:409,title:"The source changed or a removal request already exists.");
        }
    }

    [HttpGet("queue")]
    public Task<List<DocumentRemovalRow>> Queue([FromQuery,Range(1,10000)] int page=1,CancellationToken token=default) =>
        database.Database.SqlQuery<DocumentRemovalRow>($"""
            SELECT r.removal_id AS "RemovalId",r.document_id AS "DocumentId",r.selected_version AS "VersionNo",
                d.title AS "Title",r.requester_name AS "RequestedBy",r.request_reason AS "RequestReason",r.decision AS "Decision",
                r.decision_reason AS "DecisionReason",(r.restored_at IS NOT NULL) AS "Restored",r.external_status AS "ExternalStatus"
            FROM operations.document_removals r JOIN docs.documents d USING (document_id)
            WHERE operations.can_manage_document_removal(r.document_id,{Actor})
            ORDER BY r.requested_at DESC,r.removal_id LIMIT 30 OFFSET {(page-1)*30}
            """).ToListAsync(token);

    [HttpPost("{id:guid}/decision")]
    public async Task<IActionResult> Decide(Guid id,DocumentDecisionInput input,CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        if (!await CanManageAsync(id,token)) return NotFound();
        return await database.Database.SqlQuery<bool>($"""
            SELECT operations.decide_document_removal({id},{Actor},{input.Approve==true},{input.Reason.Trim()}) AS "Value"
            """).SingleAsync(token) ? NoContent() : Problem(statusCode:409,title:"A separate administrator must decide the current removal request.");
    }

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id,DocumentRestoreInput input,CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        if (!await CanManageAsync(id,token)) return NotFound();
        return await database.Database.SqlQuery<bool>($"""
            SELECT operations.restore_document_removal({id},{Actor},{input.Reason.Trim()}) AS "Value"
            """).SingleAsync(token) ? NoContent() : Problem(statusCode:409,title:"The archive entry is unavailable for restoration.");
    }

    private Task<bool> CanManageAsync(Guid id,CancellationToken token) => database.Database.SqlQuery<bool>($"""
        SELECT EXISTS (SELECT FROM operations.document_removals r WHERE r.removal_id={id}
            AND operations.can_manage_document_removal(r.document_id,{Actor})) AS "Value"
        """).SingleAsync(token);
}
