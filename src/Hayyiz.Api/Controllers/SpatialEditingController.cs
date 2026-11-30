using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Hayyiz.Api.Controllers;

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
    public Task<IActionResult> Draft(SpatialCommand command, CancellationToken token) => ExecuteAsync(async () =>
    {
        var id = await editing.DraftAsync(command, Actor, token);
        var draft = await review.ReadAsync(id, Actor, token);
        return draft is null ? NotFound() : CreatedAtAction(nameof(ReviewController.Read), "Review", new { id }, draft);
    });

    [HttpPost("snap")]
    [ProducesResponseType<SpatialSnap>(StatusCodes.Status200OK)]
    public Task<IActionResult> Snap(SpatialSnapRequest request, CancellationToken token) =>
        ExecuteAsync(async () => Ok(await editing.SnapAsync(request, Actor, token)));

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
