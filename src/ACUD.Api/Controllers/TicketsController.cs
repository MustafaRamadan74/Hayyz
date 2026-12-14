using System.ComponentModel.DataAnnotations;
using System.IO.Compression;
using System.Text;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;

namespace ACUD.Api.Controllers;

public sealed record SubmitDocumentOnly([Range(1, int.MaxValue)] int Revision, Guid DocumentId,
    [Range(1, int.MaxValue)] int VersionNo, [Required, StringLength(4000)] string Reason);
public sealed record DecideDocumentOnly([Range(1, int.MaxValue)] int Revision, [Required] bool? Approve,
    [StringLength(4000)] string? Reason);
public sealed record AssignTicketInput([Range(1,int.MaxValue)] int Revision,Guid? EditorId,
    [Required,StringLength(4000)] string Reason);
public sealed record DiscussTicketInput([Required,StringLength(4000)] string Body,bool Clarification);

[ApiController]
[Route("api/v1/tickets")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TicketsController(TicketWork work, WorkSignals signals) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public Task<List<TicketSummary>> List([FromQuery, Range(1, 10_000)] int page = 1,
        [FromQuery] bool pendingPlanning = false, CancellationToken token = default) => work.ListAsync(Actor, null, page, token, pendingPlanning);

    [HttpGet("assignment-queue")]
    public Task<List<AssignmentSummary>> AssignmentQueue([FromQuery, Range(1,10_000)] int page = 1,
        CancellationToken token = default) => work.AssignmentQueueAsync(Actor,page,token);

    [HttpPost("{ticketId:guid}/assignment")]
    public async Task<IActionResult> Assign(Guid ticketId, AssignTicketInput input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        if (!await work.AssignAsync(ticketId,Actor,input.Revision,input.EditorId,input.Reason.Trim(),token))
            return Problem(statusCode:409,title:"The assignment is unavailable. Check the revision and eligible editors.");
        await signals.ChangedAsync(ticketId);
        return NoContent();
    }

    [HttpPost("{ticketId:guid}/discussion")]
    public async Task<IActionResult> Discuss(Guid ticketId,DiscussTicketInput input,CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Body)) return BadRequest();
        if (!await work.DiscussAsync(ticketId,Actor,input.Clarification,input.Body.Trim(),token)) return NotFound();
        await signals.ChangedAsync(ticketId);
        return NoContent();
    }

    [HttpGet("{ticketId:guid}", Name = nameof(Ticket))]
    public async Task<IActionResult> Ticket(Guid ticketId, CancellationToken token)
    {
        var ticket = (await work.ListAsync(Actor, ticketId, 1, token)).SingleOrDefault();
        if (ticket is null) return NotFound();
        var sources = await work.SourcesAsync(ticketId, Actor, token);
        var events = await work.EventsAsync(ticketId, Actor, token);
        return Ok(new { ticket, sources, events });
    }

    [HttpPost("{ticketId:guid}/claim")]
    public async Task<IActionResult> Claim(Guid ticketId, CancellationToken token)
    {
        var ticket = (await work.ListAsync(Actor, ticketId, 1, token)).SingleOrDefault();
        if (ticket is null) return NotFound();
        if (!ticket.CanClaim || !await work.ClaimAsync(ticketId, Actor, token))
            return Problem(statusCode: 409, title: "The task is unavailable for claiming.");
        await signals.ChangedAsync(ticketId);
        return NoContent();
    }

    [HttpGet("{ticketId:guid}/sources/{documentId:guid}/versions/{version:int:min(1)}/download")]
    public async Task<IActionResult> Download(Guid ticketId, Guid documentId, int version, CancellationToken token)
    {
        var source = await work.DownloadAsync(ticketId, documentId, version, Actor, token);
        if (source is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(source.Content, source.ContentType, FeatureDocumentsController.SafeFilename(source.OriginalFilename) ?? "document");
    }

    [HttpGet("{ticketId:guid}/sources/{documentId:guid}/versions/{version:int:min(1)}/preview")]
    public async Task<IActionResult> Preview(Guid ticketId, Guid documentId, int version, CancellationToken token)
    {
        var source = await work.DownloadAsync(ticketId, documentId, version, Actor, token);
        if (source is null) return NotFound();
        var filename = FeatureDocumentsController.SafeFilename(source.OriginalFilename) ?? "document";
        var mediaType = FeatureDocumentsController.ValidatedMediaType(filename, source.Content);
        if (mediaType is null || (mediaType != "application/pdf" && !mediaType.StartsWith("image/", StringComparison.Ordinal)))
            return StatusCode(415);
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(filename);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(source.Content, mediaType);
    }

    [HttpGet("{ticketId:guid}/sources/{documentId:guid}/versions/{version:int:min(1)}/inspect")]
    public async Task<IActionResult> Inspect(Guid ticketId, Guid documentId, int version, CancellationToken token)
    {
        var source = await work.DownloadAsync(ticketId, documentId, version, Actor, token);
        if (source is null) return NotFound();
        var filename = FeatureDocumentsController.SafeFilename(source.OriginalFilename) ?? "document";
        return Ok(await FeatureDocumentsController.InspectContentAsync(filename, source.ContentType, source.Content, token));
    }

    [HttpPost("{ticketId:guid}/submit-document")]
    public async Task<IActionResult> SubmitDocument(Guid ticketId, SubmitDocumentOnly input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        if ((await work.ListAsync(Actor, ticketId, 1, token)).Count == 0) return NotFound();
        if (!await work.SubmitDocumentAsync(ticketId, Actor, input.Revision, input.DocumentId,
            input.VersionNo, input.Reason.Trim(), token))
            return Problem(statusCode: 409, title: "Reload the assigned ticket and current source before submitting.");
        await signals.ChangedAsync(ticketId);
        return NoContent();
    }

    [HttpPost("{ticketId:guid}/decide-document")]
    public async Task<IActionResult> DecideDocument(Guid ticketId, DecideDocumentOnly input, CancellationToken token)
    {
        if (input.Approve == false && string.IsNullOrWhiteSpace(input.Reason)) return BadRequest();
        if ((await work.ListAsync(Actor, ticketId, 1, token)).Count == 0) return NotFound();
        if (!await work.DecideDocumentAsync(ticketId, Actor, input.Revision, input.Approve == true,
            input.Reason?.Trim(), token))
            return Problem(statusCode: 409, title: "The pending document decision is unavailable or has changed.");
        await signals.ChangedAsync(ticketId);
        return NoContent();
    }

    [HttpGet("{ticketId:guid}/sources/{documentId:guid}/versions/{version:int:min(1)}/zip")]
    public async Task<IActionResult> Zip(Guid ticketId, Guid documentId, int version, CancellationToken token)
    {
        var source = await work.DownloadAsync(ticketId, documentId, version, Actor, token);
        if (source?.RelativePath is not { } path) return NotFound();
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Encoding.UTF8))
        {
            var entry = archive.CreateEntry("ACUD-Downloads/" + path, CompressionLevel.Fastest);
            await using var stream = entry.Open();
            await stream.WriteAsync(source.Content, token);
        }
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(output.ToArray(), "application/zip", $"ACUD_{ticketId:N}_v{version:D4}.zip");
    }
}
