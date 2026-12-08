using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record RemovalSummary(Guid RequestId, string RequestedBy, DateTime RequestedAt,
    bool TechnicalApproved, string? Decision, string? DecisionReason, bool Archived, bool Restored);
public sealed record RemovalDecision([Required] bool? Approve, [Required, StringLength(2000)] string Reason);
public sealed record RemovalRestore([Required, StringLength(2000)] string Reason);

[ApiController]
[Route("api/v1/admin/removals")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RemovalController(ACUDDbContext database) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public Task<List<RemovalSummary>> List([FromQuery, Range(1,10000)] int page = 1, CancellationToken token = default) =>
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

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id, RemovalRestore input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        if (!await VisibleAsync(id, token)) return NotFound();
        return await database.Database.SqlQuery<bool>($"""
            SELECT operations.restore_removal({id},{Actor},{input.Reason.Trim()}) AS "Value"
            """).SingleAsync(token) ? NoContent()
            : Problem(statusCode: 409, title: "Restoration conflicts with the current version or requires a GIS correction.");
    }

    private Task<bool> VisibleAsync(Guid id, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT operations.can_administer_removal({id},{Actor}) AS "Value"
            """).SingleAsync(token);
}
