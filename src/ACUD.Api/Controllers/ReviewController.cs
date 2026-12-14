using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Npgsql;

namespace ACUD.Api.Controllers;

/// <summary>Creates a draft in the selected scope with its initial change items.</summary>
public sealed record CreateReviewDraft(Guid ScopeId, [Required] ReviewDraftItem[] Items);

/// <summary>Replaces the change items if the draft still has the supplied revision.</summary>
public sealed record SaveReviewDraft([Range(1, int.MaxValue)] int Revision, [Required] ReviewDraftItem[] Items);

/// <summary>Submits the supplied draft revision for review.</summary>
public sealed record SubmitReviewDraft([Range(1, int.MaxValue)] int Revision);

/// <summary>Records the reviewer's reason for rejecting a request.</summary>
public sealed record RejectReviewRequest([Required, StringLength(2000)] string Reason);
public sealed record ApproveReviewRequest([StringLength(2000)] string? Reason);

[ApiController]
[Route("api/v1/review/requests")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReviewController(ReviewWorkflow workflow, DocumentStore documents, WorkSignals signals,
    MapTileCache tileCache, ILogger<ReviewController> logger) : ControllerBase
{
    private const int DraftRequestLimit = 2 * 1024 * 1024;
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public async Task<ActionResult<List<ReviewRequestSummary>>> List([FromQuery, Range(1, 10000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 25, [FromQuery] string? status = null, [FromQuery] bool own = false,
        CancellationToken token = default) => status is null or "draft" or "submitted" or "approved" or "rejected"
            ? await workflow.ListAsync(Actor, page, pageSize, token, status, own) : BadRequest();

    [HttpGet("pending-count")]
    public async Task<ActionResult<object>> PendingCount(CancellationToken token = default) =>
        Ok(new { count = await workflow.PendingCountAsync(Actor, token) });

    [HttpGet("pending-features")]
    public Task<List<PendingReviewFeature>> PendingFeatures(CancellationToken token = default) =>
        workflow.PendingFeaturesAsync(Actor, token);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ReviewRequestDetail>> Read(Guid id, CancellationToken token) =>
        await workflow.ReadAsync(id, Actor, token) is { } request ? request : NotFound();

    [HttpGet("{id:guid}/evidence")]
    public async Task<ActionResult<ReviewEvidence>> Evidence(Guid id, CancellationToken token) =>
        await workflow.EvidenceAsync(id, Actor, token) is { } result ? result : NotFound();

    [HttpGet("{id:guid}/documents/{featureId:guid}/{documentId:guid}/{version:int:min(1)}/download")]
    public async Task<IActionResult> Download(Guid id, Guid featureId, Guid documentId, int version, CancellationToken token)
    {
        var document = await documents.ReadReviewVersionAsync(id, featureId, documentId, version, Actor, token);
        if (document is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        var filename = FeatureDocumentsController.SafeFilename(document.OriginalFilename) ?? "document";
        return File(document.Content, FeatureDocumentsController.ValidatedMediaType(filename, document.Content)
            ?? document.ContentType ?? "application/octet-stream", filename);
    }

    [HttpGet("{id:guid}/documents/{featureId:guid}/{documentId:guid}/{version:int:min(1)}/preview")]
    public async Task<IActionResult> Preview(Guid id, Guid featureId, Guid documentId, int version, CancellationToken token)
    {
        var document = await documents.ReadReviewVersionAsync(id, featureId, documentId, version, Actor, token);
        if (document is null) return NotFound();
        var filename = FeatureDocumentsController.SafeFilename(document.OriginalFilename) ?? "document";
        var mediaType = FeatureDocumentsController.ValidatedMediaType(filename, document.Content);
        if (mediaType is null || (mediaType != "application/pdf" && !mediaType.StartsWith("image/", StringComparison.Ordinal)))
            return StatusCode(415);
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(filename);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(document.Content, mediaType);
    }

    [HttpGet("{id:guid}/documents/{featureId:guid}/{documentId:guid}/{version:int:min(1)}/inspect")]
    public async Task<IActionResult> Inspect(Guid id, Guid featureId, Guid documentId, int version, CancellationToken token)
    {
        var document = await documents.ReadReviewVersionAsync(id, featureId, documentId, version, Actor, token);
        if (document is null) return NotFound();
        var filename = FeatureDocumentsController.SafeFilename(document.OriginalFilename) ?? "document";
        return Ok(await FeatureDocumentsController.InspectContentAsync(filename, document.ContentType ?? "application/octet-stream", document.Content, token));
    }

    [HttpPost]
    [RequestSizeLimit(DraftRequestLimit)]
    [ProducesResponseType<ReviewRequestDetail>(StatusCodes.Status201Created)]
    public Task<IActionResult> Create(CreateReviewDraft input, CancellationToken token) =>
        ExecuteAsync(async () => await CreatedAsync(await workflow.CreateAsync(Actor, input.ScopeId, input.Items, token), token),
            null, token);

    [HttpPut("{id:guid}")]
    [RequestSizeLimit(DraftRequestLimit)]
    public Task<IActionResult> Save(Guid id, SaveReviewDraft input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.SaveAsync(id, Actor, input.Revision, input.Items, token), null, token);

    [HttpPost("{id:guid}/submit")]
    public Task<IActionResult> Submit(Guid id, SubmitReviewDraft input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.SubmitAsync(id, Actor, input.Revision, token), "submit", token);

    [HttpPost("{id:guid}/undo")]
    public Task<IActionResult> Undo(Guid id, SubmitReviewDraft input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.NavigateDraftAsync(id, Actor, input.Revision, false, token), null, token);

    [HttpPost("{id:guid}/redo")]
    public Task<IActionResult> Redo(Guid id, SubmitReviewDraft input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.NavigateDraftAsync(id, Actor, input.Revision, true, token), null, token);

    [HttpPost("{id:guid}/approve")]
    public Task<IActionResult> Approve(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ApproveReviewRequest? input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.ApproveAsync(id, Actor, token,
            string.IsNullOrWhiteSpace(input?.Reason) ? null : input.Reason.Trim()), "approve", token);

    [HttpPost("{id:guid}/reject")]
    public Task<IActionResult> Reject(Guid id, RejectReviewRequest input, CancellationToken token) =>
        ChangeAsync(id, () => workflow.RejectAsync(id, Actor, input.Reason.Trim(), token), "reject", token);

    [HttpPost("{id:guid}/revise")]
    [ProducesResponseType<ReviewRequestDetail>(StatusCodes.Status201Created)]
    public Task<IActionResult> Revise(Guid id, CancellationToken token) =>
        ExecuteAsync(async () => await CreatedAsync(await workflow.ReviseAsync(id, Actor, token), token), id, token);

    private async Task<IActionResult> CreatedAsync(Guid id, CancellationToken token) =>
        await workflow.ReadAsync(id, Actor, token) is { } request
            ? CreatedAtAction(nameof(Read), new { id }, request)
            : NotFound();

    private Task<IActionResult> ChangeAsync(Guid id, Func<Task> action, string? notifyKind, CancellationToken token) =>
        ExecuteAsync(async () =>
        {
            await action();
            var request = await workflow.ReadAsync(id, Actor, token);
            if (request is null) return NotFound();
            if (request.TicketId is Guid ticket) await signals.ChangedAsync(ticket);
            if (notifyKind is not null)
            {
                var (layerId, featureId) = ExtractTarget(request.Items);
                if (notifyKind == "submit")
                {
                    await signals.NotifyActivityAsync(new(Actor, "review_submitted",
                        "Review request submitted for review",
                        "تم إرسال طلب مراجعة جديد",
                        $"/workspace/review?request={id}", layerId, request.ScopeId, featureId, null, nameof(AccessAction.Review)));
                }
                else if (notifyKind == "approve")
                {
                    tileCache.Clear();
                    await signals.MapUpdatedAsync(request.ScopeId, layerId, featureId);
                    await signals.NotifyActivityAsync(new(Actor, "review_approved",
                        DecisionMessage("Review request approved", request.DecisionReason),
                        DecisionMessage("تم اعتماد طلب المراجعة", request.DecisionReason),
                        $"/workspace/review?request={id}", layerId, request.ScopeId, featureId, request.ProposerId));
                }
                else if (notifyKind == "reject")
                {
                    await signals.MapUpdatedAsync(request.ScopeId, layerId, featureId);
                    await signals.NotifyActivityAsync(new(Actor, "review_rejected",
                        DecisionMessage("Review request rejected", request.DecisionReason),
                        DecisionMessage("تم رفض طلب المراجعة", request.DecisionReason),
                        $"/workspace/review?request={id}", layerId, request.ScopeId, featureId, request.ProposerId));
                }
            }
            return Ok(request);
        }, id, token);

    private static string DecisionMessage(string title, string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? title : $"{title} — {reason}";

    private static (string? LayerId, Guid? FeatureId) ExtractTarget(System.Text.Json.JsonElement items)
    {
        if (items.ValueKind != System.Text.Json.JsonValueKind.Array) return (null, null);
        foreach (var item in items.EnumerateArray())
        {
            string? layerId = item.TryGetProperty("layerId", out var l) && l.ValueKind == System.Text.Json.JsonValueKind.String
                ? l.GetString() : null;
            Guid? featureId = item.TryGetProperty("featureId", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.String
                && Guid.TryParse(f.GetString(), out var parsed) ? parsed : null;
            if (layerId is not null || featureId is not null) return (layerId, featureId);
        }
        return (null, null);
    }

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
            logger.LogInformation("Database authorization rejected a review action: {Reason}",error.MessageText);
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
