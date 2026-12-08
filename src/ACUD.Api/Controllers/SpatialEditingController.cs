using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace ACUD.Api.Controllers;

[ApiController]
[Route("api/v1/spatial")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SpatialEditingController(SpatialEditing editing, ReviewWorkflow review) : ControllerBase
{
    private const int RequestLimit = 2 * 1024 * 1024;
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpPost("preview")]
    [RequestSizeLimit(RequestLimit)]
    [ProducesResponseType<SpatialPreview>(StatusCodes.Status200OK)]
    public Task<IActionResult> Preview(SpatialCommand command, CancellationToken token) =>
        ExecuteAsync(async () => Ok(await editing.PreviewAsync(command, Actor, token)));

    [HttpPost("drafts")]
    [RequestSizeLimit(RequestLimit)]
    [ProducesResponseType<ReviewRequestDetail>(StatusCodes.Status201Created)]
    public Task<IActionResult> Draft(SpatialCommand command, [FromQuery] Guid? ticketId, [FromQuery] Guid? sourceDocument,
        [FromQuery] int? sourceVersion, CancellationToken token) => ExecuteAsync(async () =>
    {
        var id = await editing.DraftAsync(command, Actor, token, ticketId: ticketId,
            sourceDocument: sourceDocument, sourceVersion: sourceVersion);
        var draft = await review.ReadAsync(id, Actor, token);
        return draft is null ? NotFound() : CreatedAtAction(nameof(ReviewController.Read), "Review", new { id }, draft);
    });

    [HttpPut("drafts/{id:guid}")]
    [RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Save(Guid id, SpatialDraftRevision draft, CancellationToken token) => ExecuteAsync(async () =>
    {
        await editing.DraftAsync(draft.Command, Actor, token, id, draft.Revision);
        return Ok(await review.ReadAsync(id, Actor, token));
    });

    [HttpPost("shared-preview")]
    [RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> PreviewBoundary(SharedBoundaryCommand boundary, CancellationToken token) =>
        ExecuteAsync(async () => Ok(await editing.PreviewBoundaryAsync(boundary, Actor, token)));

    [HttpPost("shared-drafts")]
    [RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> CreateBoundary(SharedBoundaryCommand boundary, [FromQuery] Guid? ticketId,
        [FromQuery] Guid? sourceDocument, [FromQuery] int? sourceVersion, CancellationToken token) => ExecuteAsync(async () =>
    {
        var id = await editing.DraftBoundaryAsync(boundary, Actor, token, ticketId: ticketId,
            sourceDocument: sourceDocument, sourceVersion: sourceVersion);
        return CreatedAtAction(nameof(ReviewController.Read), "Review", new { id }, await review.ReadAsync(id, Actor, token));
    });

    [HttpPut("shared-drafts/{id:guid}")]
    [RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> SaveBoundary(Guid id, SharedBoundaryRevision draft, CancellationToken token) => ExecuteAsync(async () =>
    {
        await editing.DraftBoundaryAsync(draft.Boundary, Actor, token, id, draft.Revision);
        return Ok(await review.ReadAsync(id, Actor, token));
    });

    [HttpPost("snap")]
    [ProducesResponseType<SpatialSnap>(StatusCodes.Status200OK)]
    public Task<IActionResult> Snap(SpatialSnapRequest request, CancellationToken token) =>
        ExecuteAsync(async () => Ok(await editing.SnapAsync(request, Actor, token)));

    [HttpPost("snap-layers")]
    public Task<IActionResult> SnapLayers(SpatialLayerSnapRequest request, CancellationToken token) =>
        ExecuteAsync(async () =>
        {
            var snap = await editing.SnapLayersAsync(request, Actor, token);
            return snap is null ? NoContent() : Ok(snap);
        });

    private async Task<IActionResult> ExecuteAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ReviewWorkflowException error)
        {
            return error.Failure switch
            {
                ReviewFailure.NotFound => NotFound(),
                ReviewFailure.Forbidden => Problem(statusCode: 403, title: error.Message),
                ReviewFailure.Conflict => Problem(statusCode: 409, title: error.Message),
                _ => Problem(statusCode: 400, title: error.Message)
            };
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.SerializationFailure
            or PostgresErrorCodes.DeadlockDetected)
        {
            return Problem(statusCode: 409, title: "The approved geometry changed during this operation.");
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InvalidParameterValue)
        {
            return Problem(statusCode: 400, title: "The spatial edit is invalid.", detail: error.MessageText);
        }
        catch (PostgresException error) when (error.SqlState.StartsWith("22", StringComparison.Ordinal))
        {
            return Problem(statusCode: 400, title: "Geometry or attributes are outside the accepted format.");
        }
    }
}
