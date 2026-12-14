using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using ACUD.Api.Security;
using ACUD.Data;
using ExcelDataReader;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.VisualBasic.FileIO;
using Npgsql;

namespace ACUD.Api.Controllers;

public sealed record AttachmentLimits(int FileBytes)
{
    public const int DefaultFileBytes = 50 * 1024 * 1024;
    public const int MaxRequestBytes = DefaultFileBytes + 64 * 1024;
}

[ApiController]
[Route("api/v1/features/{featureId:guid}/documents")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FeatureDocumentsController(DocumentStore documents, ParcelReads parcels, AttachmentLimits limits,
    OfficialIntake intake, WorkSignals signals, UserManager<ACUDUser> users)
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

    [HttpGet("{documentId:guid}/versions/{version:int:min(1)}/inspect")]
    public async Task<IActionResult> Inspect(Guid featureId, Guid documentId, int version, CancellationToken token)
    {
        var file = await documents.ReadVersionContentAsync(featureId, documentId, version, Actor, token);
        if (file is null) return NotFound();
        var filename = SafeFilename(file.OriginalFilename) ?? "document";
        return Ok(await InspectContentAsync(filename, file.ContentType, file.Content, token));
    }

    internal static async Task<object> InspectContentAsync(string filename, string contentType, byte[] content, CancellationToken token)
    {
        var ext = Path.GetExtension(filename).ToLowerInvariant();
        if (ext is ".pdf" or ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif")
            return new { kind = "embed", filename, contentType = ValidatedMediaType(filename, content) ?? contentType };

        if (ext is ".xlsx" or ".xls")
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                using var ms = new MemoryStream(content, writable: false);
                using var reader = ext == ".xlsx"
                    ? ExcelReaderFactory.CreateOpenXmlReader(ms)
                    : ExcelReaderFactory.CreateBinaryReader(ms);
                var sheets = new List<object>();
                do
                {
                    var name = string.IsNullOrWhiteSpace(reader.Name) ? $"Sheet {sheets.Count + 1}" : reader.Name;
                    var cols = new List<string>();
                    var rows = new List<string?[]>();
                    if (reader.Read())
                    {
                        for (var c = 0; c < Math.Min(reader.FieldCount, 50); c++)
                            cols.Add(Convert.ToString(reader.GetValue(c), CultureInfo.InvariantCulture)?.Trim() is { Length: > 0 } h ? h : $"Col {c + 1}");
                        while (rows.Count < 400 && reader.Read())
                        {
                            var row = new string?[cols.Count];
                            for (var c = 0; c < cols.Count; c++)
                                row[c] = Convert.ToString(reader.GetValue(c), CultureInfo.InvariantCulture);
                            rows.Add(row);
                        }
                    }
                    sheets.Add(new { name, columns = cols, rows });
                } while (sheets.Count < 10 && reader.NextResult());
                return new { kind = "spreadsheet", filename, sheets };
            }
            catch (Exception)
            {
                return new { kind = "card", filename, contentType, extension = ext, sizeBytes = content.Length };
            }
        }

        if (ext == ".csv")
        {
            using var ms = new MemoryStream(content, writable: false);
            using var parser = new TextFieldParser(ms, new UTF8Encoding(false, false), detectEncoding: true);
            parser.SetDelimiters(",");
            parser.HasFieldsEnclosedInQuotes = true;
            var cols = (parser.ReadFields() ?? []).Take(50).ToArray();
            var rows = new List<string?[]>();
            while (!parser.EndOfData && rows.Count < 400)
                rows.Add((parser.ReadFields() ?? []).Take(cols.Length).ToArray());
            return new { kind = "spreadsheet", filename, sheets = new[] { new { name = filename, columns = cols, rows } } };
        }

        if (ext is ".txt" or ".json" or ".geojson" or ".prj" or ".cpg" or ".kml")
        {
            var text = new UTF8Encoding(false, false).GetString(content, 0, Math.Min(content.Length, 250_000));
            return new { kind = "text", filename, text };
        }

        if (ext == ".docx")
        {
            try
            {
                using var ms = new MemoryStream(content, writable: false);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                var entry = zip.GetEntry("word/document.xml");
                if (entry is not null && entry.Length <= 8 * 1024 * 1024)
                {
                    await using var es = entry.Open();
                    var doc = await XDocument.LoadAsync(es, LoadOptions.None, token);
                    XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                    var paragraphs = doc.Descendants(w + "p")
                        .Select(p => string.Concat(p.Descendants(w + "t").Select(t => t.Value)).Trim())
                        .Where(s => s.Length > 0)
                        .Take(1000)
                        .ToArray();
                    return new { kind = "document", filename, paragraphs };
                }
            }
            catch (Exception)
            {
                // Fallback to card below on malformed docx
            }
        }

        return new { kind = "card", filename, contentType, extension = ext, sizeBytes = content.Length };
    }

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
        IFormFile file, [FromForm, StringLength(240)] string? title, [FromForm] DateOnly? documentDate,
        [FromForm, StringLength(4000)] string? reason, [FromForm, StringLength(63)] string? rootId,
        CancellationToken token) =>
        UploadAsync(featureId, null, file, string.IsNullOrWhiteSpace(title) ? SafeFilename(file.FileName) ?? "Document" : title.Trim(),
            documentDate, uploadKey, reason, null, rootId, token);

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

        if (Path.GetExtension(filename).ToLowerInvariant() is ".dwg" or ".dxf")
        {
            var account = await users.GetUserAsync(User);
            if (account is null || !await users.IsInRoleAsync(account, "Planning Sector Engineer")) return Forbid();
        }

        var content = new byte[(int)file.Length];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(content, token);
        var mediaType = ValidatedMediaType(filename, content);
        if (mediaType is null)
            return Problem(statusCode: 415, title: "Unsupported or invalid file signature. Allowed: PDF, Images, Office (XLSX/XLS/CSV/DOCX/DOC/PPTX/PPT), TXT, DWG, DXF, ZIP.");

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
            $"/workspace/office?feature={featureId}&tab=documents", null, null, featureId));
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
            return File(file.Content, mediaType ?? file.ContentType ?? "application/octet-stream", filename ?? "document");
        if (mediaType is null || (!mediaType.StartsWith("image/", StringComparison.Ordinal) && mediaType != "application/pdf"))
            return Problem(statusCode: 415, title: "This document version must be inspected or downloaded.");
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(filename!);
        Response.Headers.ContentDisposition = disposition.ToString();
        return File(file.Content, mediaType);
    }

    internal static string? SafeFilename(string source)
    {
        var filename = Path.GetFileName(source.Replace('\\', '/')).Trim();
        return filename.Length is > 0 and <= 240 && !filename.Any(char.IsControl) ? filename : null;
    }

    internal static string? ValidatedMediaType(string filename, ReadOnlySpan<byte> content)
    {
        var ext = Path.GetExtension(filename).ToLowerInvariant();
        var isZip = content.Length >= 4 && content[0] == (byte)'P' && content[1] == (byte)'K' && content[2] == 0x03 && content[3] == 0x04;
        var isOle2 = content.Length >= 8 && content.StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });

        return ext switch
        {
            ".pdf" when content.StartsWith("%PDF-"u8) => "application/pdf",
            ".jpeg" or ".jpg" when content.StartsWith(new byte[] { 0xff, 0xd8, 0xff }) => "image/jpeg",
            ".png" when content.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }) => "image/png",
            ".gif" when content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8) => "image/gif",
            ".webp" when content.Length >= 12 && content[..4].SequenceEqual("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8) => "image/webp",
            ".xlsx" when isZip && WorkbookAttachment.IsValid(content.ToArray()) => WorkbookAttachment.MediaType,
            ".docx" when isZip => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".pptx" when isZip => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".zip" when isZip => "application/zip",
            ".xls" when isOle2 => "application/vnd.ms-excel",
            ".doc" when isOle2 => "application/msword",
            ".ppt" when isOle2 => "application/vnd.ms-powerpoint",
            ".csv" when content.Length > 0 && !content.Contains((byte)0) => "text/csv",
            ".txt" when content.Length > 0 && !content.Contains((byte)0) => "text/plain",
            ".dwg" when content.Length >= 6 && content[..4].SequenceEqual("AC10"u8) => "image/vnd.dwg",
            ".dxf" when content.Length > 8 && Encoding.ASCII.GetString(content[..Math.Min(content.Length, 4096)]).Contains("SECTION", StringComparison.Ordinal) => "image/vnd.dxf",
            _ => null
        };
    }
}
