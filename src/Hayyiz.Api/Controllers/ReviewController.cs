using System.ComponentModel.DataAnnotations;
using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Hayyiz.Api.Controllers;

/// <summary>Creates a draft in the selected scope with its initial change items.</summary>
public sealed record CreateReviewDraft(Guid ScopeId, [Required] ReviewDraftItem[] Items);

/// <summary>Replaces the change items if the draft still has the supplied revision.</summary>
public sealed record SaveReviewDraft([Range(1, int.MaxValue)] int Revision, [Required] ReviewDraftItem[] Items);

/// <summary>Submits the supplied draft revision for review.</summary>
public sealed record SubmitReviewDraft([Range(1, int.MaxValue)] int Revision);

/// <summary>Records the reviewer's reason for rejecting a request.</summary>
public sealed record RejectReviewRequest([Required, StringLength(2000)] string Reason);

[ApiController]
[Route("api/v1/review/requests")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReviewController(ReviewWorkflow workflow) : ControllerBase
{
    private const int DraftRequestLimit = 2 * 1024 * 1024;
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public async Task<ActionResult<List<ReviewRequestSummary>>> List([FromQuery, Range(1, 10000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 25, CancellationToken token = default) =>
        await workflow.ListAsync(Actor, page, pageSize, token);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ReviewRequestDetail>> Read(Guid id, CancellationToken token) =>
        await workflow.ReadAsync(id, Actor, token) is { } request ? request : NotFound();

    [HttpPost]
    [RequestSizeLimit(DraftRequestLimit)]
    [ProducesResponseType<ReviewRequestDetail>(StatusCodes.Status201Created)]
    public Task<IActionResult> Create(CreateReviewDraft input, CancellationToken token) =>
        ExecuteAsync(async () => await CreatedAsync(await workflow.CreateAsync(Actor, input.ScopeId, input.Items, token), token),
            null, token);

    [HttpPut("{id:guid}")]
    [RequestSizeLimit(DraftRequestLimit)]
    public Task<IActionResult> Save(Guid id, SaveReviewDraft input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.SaveAsync(id, Actor, input.Revision, input.Items, token), token);

    [HttpPost("{id:guid}/submit")]
    public Task<IActionResult> Submit(Guid id, SubmitReviewDraft input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.SubmitAsync(id, Actor, input.Revision, token), token);

    [HttpPost("{id:guid}/approve")]
    public Task<IActionResult> Approve(Guid id, CancellationToken token) =>
        ChangeAsync(id, () => workflow.ApproveAsync(id, Actor, token), token);

    [HttpPost("{id:guid}/reject")]
    public Task<IActionResult> Reject(Guid id, RejectReviewRequest input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.RejectAsync(id, Actor, input.Reason.Trim(), token), token);

    [HttpPost("{id:guid}/revise")]
    [ProducesResponseType<ReviewRequestDetail>(StatusCodes.Status201Created)]
    public Task<IActionResult> Revise(Guid id, CancellationToken token) =>
        ExecuteAsync(async () => await CreatedAsync(await workflow.ReviseAsync(id, Actor, token), token), id, token);

    private async Task<IActionResult> CreatedAsync(Guid id, CancellationToken token) =>
        await workflow.ReadAsync(id, Actor, token) is { } request
            ? CreatedAtAction(nameof(Read), new { id }, request)
            : NotFound();

    private Task<IActionResult> ChangeAsync(Guid id, Func<Task> action, CancellationToken token) =>
        ExecuteAsync(async () =>
        {
            await action();
            return await workflow.ReadAsync(id, Actor, token) is { } request ? Ok(request) : NotFound();
        }, id, token);

    private async Task<IActionResult> ExecuteAsync(Func<Task<IActionResult>> action, Guid? id, CancellationToken token)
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
                ReviewFailure.Invalid => Problem(statusCode: 400, title: error.Message),
                _ => await ConflictAsync(id, error.Message, token)
            };
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.SerializationFailure
            or PostgresErrorCodes.DeadlockDetected)
        {
            return await ConflictAsync(id, "The request changed during this operation. Inspect the current comparison.", token);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return Problem(statusCode: 403, title: "The scoped grant is required for this operation.");
        }
        catch (PostgresException error) when (error.SqlState.StartsWith("22", StringComparison.Ordinal)
            || error.SqlState is PostgresErrorCodes.NotNullViolation or PostgresErrorCodes.CheckViolation)
        {
            return Problem(statusCode: 400, title: "The request contains invalid geometry or feature values.");
        }
    }

    private async Task<IActionResult> ConflictAsync(Guid? id, string title, CancellationToken token)
    {
        var current = id is Guid key ? await workflow.ReadAsync(key, Actor, token) : null;
        return Problem(statusCode: 409, title: title,
            extensions: new Dictionary<string, object?> { ["current"] = current });
    }
}
