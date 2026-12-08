using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace ACUD.Api.Controllers;

public sealed record AttachmentLimits(int FileBytes)
{
    public const int DefaultFileBytes = 25 * 1024 * 1024;
    public const int MaxRequestBytes = DefaultFileBytes + 64 * 1024;
}

[ApiController]
[Route("api/v1/features/{featureId:guid}/documents")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FeatureDocumentsController(DocumentStore documents, ParcelReads parcels, AttachmentLimits limits,
    OfficialIntake intake, WorkSignals signals)
    : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public async Task<ActionResult<List<DocumentVersionInfo>>> List(Guid featureId,
        [FromQuery, Range(1, 10000)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 25,
        CancellationToken token = default) =>
        await parcels.VisibleAsync(Actor, featureId, token)
            ? await intake.IncludeReceiptsAsync(await documents.ListDocumentsAsync(featureId, Actor, page, pageSize, token), Actor, token)
            : NotFound();

    [HttpGet("{documentId:guid}/versions")]
    public async Task<ActionResult<List<DocumentVersionInfo>>> Versions(Guid featureId, Guid documentId,
        [FromQuery, Range(1, 10000)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 25,
        CancellationToken token = default) =>
        await parcels.VisibleAsync(Actor, featureId, token)
            && await documents.HasFeatureDocumentAsync(featureId, documentId, token)
            ? await intake.IncludeReceiptsAsync(await documents.ListDocumentVersionsAsync(featureId, documentId, Actor, page, pageSize, token), Actor, token)
            : NotFound();

    [HttpGet("{documentId:guid}/versions/{version:int:min(1)}", Name = nameof(Version))]
    public async Task<ActionResult<DocumentVersionInfo>> Version(Guid featureId, Guid documentId, int version,
        CancellationToken token) =>
        await documents.ReadMetadataAsync(featureId, documentId, version, Actor, token) is { } metadata
            ? await IncludeReceiptAsync(metadata, token) : NotFound();

    [HttpGet("{documentId:guid}/versions/{version:int:min(1)}/preview")]
    public Task<IActionResult> Preview(Guid featureId, Guid documentId, int version, CancellationToken token) =>
        ServeAsync(featureId, documentId, version, download: false, token);

    [HttpGet("{documentId:guid}/versions/{version:int:min(1)}/download")]
    public Task<IActionResult> Download(Guid featureId, Guid documentId, int version, CancellationToken token) =>
        ServeAsync(featureId, documentId, version, download: true, token);

    [HttpPost]
    [IgnoreAntiforgeryToken]
    [ServiceFilter<FeatureDocumentUploadAccess>]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(AttachmentLimits.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = AttachmentLimits.MaxRequestBytes, ValueCountLimit = 8)]
    [ProducesResponseType<DocumentVersionInfo>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    public Task<ActionResult<DocumentVersionInfo>> Create(Guid featureId,
        [FromHeader(Name = "Idempotency-Key"), Required] Guid? uploadKey,
        IFormFile file, [FromForm, Required, StringLength(240)] string title, [FromForm] DateOnly? documentDate,
        [FromForm, StringLength(4000)] string? reason, [FromForm, StringLength(63)] string? rootId,
        CancellationToken token) =>
        UploadAsync(featureId, null, file, title.Trim(), documentDate, uploadKey, reason, null, rootId, token);

    [HttpPost("{documentId:guid}/versions")]
    [IgnoreAntiforgeryToken]
    [ServiceFilter<FeatureDocumentUploadAccess>]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(AttachmentLimits.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = AttachmentLimits.MaxRequestBytes, ValueCountLimit = 8)]
    [ProducesResponseType<DocumentVersionInfo>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    public Task<ActionResult<DocumentVersionInfo>> Append(Guid featureId, Guid documentId,
        [FromHeader(Name = "Idempotency-Key"), Required] Guid? uploadKey,
        IFormFile file, [FromForm] DateOnly? documentDate, [FromForm, StringLength(4000)] string? reason,
        [FromForm, Range(1, int.MaxValue)] int? expectedVersion, [FromForm, StringLength(63)] string? rootId,
        CancellationToken token) =>
        UploadAsync(featureId, documentId, file, null, documentDate, uploadKey, reason, expectedVersion, rootId, token);

    private async Task<ActionResult<DocumentVersionInfo>> UploadAsync(Guid featureId, Guid? documentId, IFormFile file,
        string? title, DateOnly? documentDate, Guid? uploadKey, string? reason, int? expectedVersion, string? rootId,
        CancellationToken token)
    {
        if (uploadKey is null || uploadKey == Guid.Empty)
            return Problem(statusCode: 400, title: "Supply a non-empty UUID in Idempotency-Key.");
        if (Request.Form.Files.Count != 1 || file.Length == 0 || title?.Length == 0)
            return Problem(statusCode: 400, title: "Supply one non-empty file and a title when creating a document.");
        if (file.Length > limits.FileBytes)
            return Problem(statusCode: 413, title: $"Attachments may contain at most {limits.FileBytes} bytes.");

        var filename = SafeFilename(file.FileName);
        if (filename is null)
            return Problem(statusCode: 400, title: "Supply a valid filename of at most 240 characters.");

        var content = new byte[(int)file.Length];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(content, token);
        var mediaType = Path.GetExtension(filename).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            ? WorkbookAttachment.IsValid(content) ? WorkbookAttachment.MediaType : null
            : ValidatedMediaType(filename, content);
        if (mediaType is null)
            return Problem(statusCode: 415, title: "Upload a valid PDF, JPEG, PNG, or XLSX file.");

        var upload = new DocumentUpload(uploadKey.Value, filename, mediaType, content, documentDate);
        var actor = Actor;
        IntakeReceipt receipt;
        try
        {
            receipt = await intake.UploadAsync(new(featureId, null, null, [], null, reason?.Trim(), expectedVersion, rootId),
                documentId, actor, title, upload, token);
        }
        catch (UnauthorizedAccessException)
        {
            return await parcels.VisibleAsync(actor, featureId, token) ? StatusCode(403) : NotFound();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (IntakeRevisionConflictException)
        {
            return Problem(statusCode: 409, title: "The current source version changed. Reload before uploading.");
        }
        catch (IntakeCapacityException)
        {
            return Problem(statusCode: 507, title: "The official source storage quota has been reached.");
        }
        catch (IntakeDestinationException)
        {
            return Problem(statusCode: 422, title: "No authorized storage destination is available for this upload.");
        }
        catch (Exception error) when (error is UploadKeyConflictException
            or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: null })
        {
            return Problem(statusCode: 409, title: "The upload key is bound to a different request.");
        }

        if (receipt.TicketId is Guid ticket) await signals.ChangedAsync(ticket);
        await signals.NotifyActivityAsync(new(actor, "document_uploaded",
            $"New document uploaded: {title}",
            $"تم رفع مستند جديد على القطعة: {title}",
            $"/workspace?feature={featureId}", null, null, featureId));
        var metadata = await documents.ReadMetadataAsync(featureId, receipt.DocumentId, receipt.VersionNo, actor, token);
        return metadata is null ? NotFound() : CreatedAtRoute(nameof(Version),
            new { featureId, documentId = receipt.DocumentId, version = receipt.VersionNo },
            metadata with { TicketId = receipt.TicketId, MirrorStatus = receipt.MirrorStatus });
    }

    private async Task<DocumentVersionInfo> IncludeReceiptAsync(DocumentVersionInfo metadata, CancellationToken token)
    {
        var receipt = await intake.ReadReceiptAsync(metadata.DocumentId, metadata.VersionNo, Actor, token);
        return metadata with { TicketId = receipt?.TicketId, MirrorStatus = receipt?.MirrorStatus ?? "LegacyDatabaseOnly" };
    }

    private async Task<IActionResult> ServeAsync(Guid featureId, Guid documentId, int version, bool download,
        CancellationToken token)
    {
        var file = await documents.ReadVersionContentAsync(featureId, documentId, version, Actor, token);
        if (file is null) return NotFound();
        var filename = SafeFilename(file.OriginalFilename);
        var mediaType = filename is null ? null : ValidatedMediaType(filename, file.Content);
        Response.Headers.XContentTypeOptions = "nosniff";
        if (download)
            return File(file.Content, file.ContentType == WorkbookAttachment.MediaType
                ? file.ContentType : mediaType ?? "application/octet-stream", filename ?? "document");
        if (mediaType is null)
            return Problem(statusCode: 415, title: "This document version cannot be previewed.");
        Response.Headers.ContentDisposition = "inline";
        return File(file.Content, mediaType);
    }

    internal static string? SafeFilename(string source)
    {
        var filename = Path.GetFileName(source.Replace('\\', '/')).Trim();
        return filename.Length is > 0 and <= 240 && !filename.Any(char.IsControl) ? filename : null;
    }

    internal static string? ValidatedMediaType(string filename, ReadOnlySpan<byte> content) =>
        Path.GetExtension(filename).ToLowerInvariant() switch
        {
            ".pdf" when content.StartsWith("%PDF-"u8) => "application/pdf",
            ".jpeg" or ".jpg" when content.StartsWith(new byte[] { 0xff, 0xd8, 0xff }) => "image/jpeg",
            ".png" when content.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }) => "image/png",
            _ => null
        };
}
