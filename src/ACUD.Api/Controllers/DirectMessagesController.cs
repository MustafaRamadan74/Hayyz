using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace ACUD.Api.Controllers;

// The hub only signals changes. All conversation content is fetched through authorized HTTP reads.
[Authorize]
public sealed class ChatHub : Hub { }

public sealed record ChatSend(Guid RecipientId, Guid ClientMessageId, [StringLength(4000)] string? Body, Guid? ReplyToId,
    List<IFormFile>? Files, Guid? FeatureId, Guid? DocumentId, [Range(1, int.MaxValue)] int? VersionNo);

public sealed record ChatRead([Range(1, long.MaxValue)] long Position);

[ApiController]
[Route("api/v1/chat")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DirectMessagesController(DirectMessages chat, AttachmentLimits limits, IHubContext<ChatHub> hub,
    WorkSignals signals, ILogger<DirectMessagesController> logger) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("people")]
    public Task<List<ChatPerson>> People([FromQuery, StringLength(80)] string? q,
        [FromQuery, Range(1, 10000)] int page = 1, CancellationToken token = default) =>
        chat.PeopleAsync(Actor, q?.Trim() ?? "", page, token);

    [HttpGet("inbox")]
    public Task<List<ChatThread>> Inbox(CancellationToken token) => chat.InboxAsync(Actor, token);

    [HttpGet("conversations/{id:guid}")]
    public async Task<ActionResult<List<ChatMessage>>> History(Guid id,
        [FromQuery, Range(0, long.MaxValue)] long after = 0,
        [FromQuery, Range(0, long.MaxValue)] long before = 0, CancellationToken token = default) =>
        await chat.ContainsAsync(id, Actor, token) ? await chat.HistoryAsync(id, Actor, after, before, token) : NotFound();

    [HttpPost("conversations/{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, ChatRead input, CancellationToken token)
    {
        if (!await chat.ContainsAsync(id, Actor, token)) return NotFound();
        await chat.MarkAsync(id, Actor, input.Position, token);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await hub.Clients.User(Actor.ToString()).SendAsync("Changed", timeout.Token);
        }
        catch (Exception error) { logger.LogWarning(error, "Could not signal read update."); }
        return NoContent();
    }

    [HttpPost("messages")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(AttachmentLimits.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = AttachmentLimits.MaxRequestBytes, ValueCountLimit = 12)]
    public async Task<IActionResult> Send([FromForm] ChatSend input, CancellationToken token)
    {
        var actor = Actor;
        var body = input.Body?.Trim() ?? "";
        if (input.RecipientId == Guid.Empty || input.RecipientId == actor || input.ClientMessageId == Guid.Empty)
            return Problem(statusCode: 400, title: "Choose another employee and supply a message ID.");
        var files = input.Files ?? [];
        if (files.Count != Request.Form.Files.Count || files.Count > 4 || files.Any(file => file.Length == 0))
            return Problem(statusCode: 400, title: "Supply at most four non-empty attachments.");
        if (files.Sum(file => file.Length) > limits.FileBytes)
            return Problem(statusCode: 413, title: "The combined attachments exceed the upload limit.");
        ChatFeatureLink? link = null;
        if (input.FeatureId is Guid feature && input.DocumentId is Guid document && input.VersionNo is int version)
            link = new ChatFeatureLink(feature, document, version);
        else if (input.FeatureId.HasValue || input.DocumentId.HasValue || input.VersionNo.HasValue)
            return Problem(statusCode: 400, title: "Supply the complete feature document reference.");
        if (body.Length == 0 && files.Count == 0 && link is null)
            return Problem(statusCode: 400, title: "Write a message or attach a file.");

        var uploads = new List<DocumentUpload>();
        foreach (var file in files)
        {
            var name = FeatureDocumentsController.SafeFilename(file.FileName);
            var bytes = new byte[(int)file.Length];
            await using var stream = file.OpenReadStream();
            await stream.ReadExactlyAsync(bytes, token);
            var type = name is null ? null : FeatureDocumentsController.ValidatedMediaType(name, bytes);
            if (name is null || type is null)
                return Problem(statusCode: 415, title: "Unsupported attachment type. Use PDF, Images, Office documents, CAD, CSV, TXT, or ZIP.");
            uploads.Add(new DocumentUpload(Guid.NewGuid(), name, type, bytes));
        }

        ChatReceipt result;
        try { result = await chat.SendAsync(actor, input.RecipientId, input.ClientMessageId, body, input.ReplyToId, uploads, link, token); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UploadKeyConflictException) { return Problem(statusCode: 409, title: "This message ID was used for different content."); }

        if (result.Created)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await hub.Clients.Users([actor.ToString(), input.RecipientId.ToString()]).SendAsync("Changed", timeout.Token);
            }
            catch (Exception error) { logger.LogWarning(error, "Could not signal a committed chat update."); }

            var senderName = await chat.SenderNameAsync(actor, token) ?? (User.Identity?.Name is { Length: > 0 } u ? u : "Colleague");
            var rawPreview = body.Length > 0
                ? body
                : link is not null
                    ? "Linked parcel document"
                    : $"{files.Count} attachment(s)";
            var shortPreview = rawPreview.Length > 72 ? rawPreview[..69] + "..." : rawPreview;
            await signals.NotifyActivityAsync(new(
                actor,
                "direct_message",
                $"New message from {senderName}: {shortPreview}",
                $"رسالة جديدة من {senderName}: {shortPreview}",
                $"/workspace/messages?user={actor}",
                null,
                null,
                link?.FeatureId,
                input.RecipientId));
        }
        return result.Created ? CreatedAtAction(nameof(History), new { id = result.ConversationId }, result) : Ok(result);
    }

    [HttpGet("messages/{messageId:guid}/attachments/{documentId:guid}")]
    public async Task<IActionResult> Download(Guid messageId, Guid documentId, [FromQuery] int? inline = null, CancellationToken token = default) =>
        Serve(await chat.DownloadAsync(messageId, documentId, Actor, token), inline == 1);

    [HttpGet("messages/{messageId:guid}/feature-document")]
    public async Task<IActionResult> Original(Guid messageId, [FromQuery] int? inline = null, CancellationToken token = default) =>
        Serve(await chat.DownloadOriginalAsync(messageId, Actor, token), inline == 1);

    private IActionResult Serve(DocumentContent? file, bool inline)
    {
        if (file is null) return NotFound();
        var filename = FeatureDocumentsController.SafeFilename(file.OriginalFilename) ?? "document";
        var mediaType = FeatureDocumentsController.ValidatedMediaType(filename, file.Content)
            ?? (string.Equals(Path.GetExtension(filename), ".pdf", StringComparison.OrdinalIgnoreCase) && file.Content.AsSpan().StartsWith("%PDF-"u8)
                ? "application/pdf"
                : string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType);
        Response.Headers.XContentTypeOptions = "nosniff";
        if (inline)
        {
            Response.Headers.ContentType = mediaType;
            var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(filename);
            Response.Headers.ContentDisposition = disposition.ToString();
            return File(file.Content, mediaType);
        }
        return File(file.Content, mediaType, filename);
    }
}
