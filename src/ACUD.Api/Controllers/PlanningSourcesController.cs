using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace ACUD.Api.Controllers;

public sealed record PlanningSourceUpload(IFormFile File, Guid ScopeId, [Required, StringLength(80)] string LayerId,
    [Required, StringLength(4000)] string Reason, [StringLength(240)] string? Title,
    [StringLength(48_000)] string? Area, [MaxLength(50)] Guid[]? FeatureIds,
    [Range(1, int.MaxValue)] int? ExpectedVersion, [StringLength(63)] string? RootId);

[ApiController]
[Route("api/v1/planning/sources")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed partial class PlanningSourcesController(AccessCatalog access, OfficialIntake intake,
    AttachmentLimits limits, WorkSignals signals) : ControllerBase
{
    private const int FileLimit = 8 * 1024 * 1024;
    private const int RequestLimit = FileLimit + 64 * 1024;

    [HttpPost]
    [HttpPost("{documentId:guid}/versions")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestLimit, ValueCountLimit = 60)]
    public async Task<ActionResult<IntakeReceipt>> Upload([FromRoute] Guid? documentId,
        [FromHeader(Name = "Idempotency-Key"), Required] Guid? key, [FromForm] PlanningSourceUpload input,
        CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await access.AllowsLayerScopeAsync(actor, input.LayerId, input.ScopeId, AccessAction.View, token) ||
            !await access.AllowsLayerScopeAsync(actor, input.LayerId, input.ScopeId, AccessAction.UploadPlanningSource, token))
            return Forbid();
        var features = (input.FeatureIds ?? []).Distinct().Order().ToArray();
        if (key is null || key == Guid.Empty || string.IsNullOrWhiteSpace(input.Reason)
            || (features.Length == 0 && input.Area is null)
            || (documentId is not null && input.ExpectedVersion is null))
            return Problem(statusCode: 400, title: "Supply an upload key, reason and work area or parcels. Updates require the current version.");
        if (input.Area is not null && !IsPolygon(input.Area))
            return Problem(statusCode: 400, title: "Supply a Polygon or MultiPolygon in EPSG:22992.");
        var ceiling = Math.Min(FileLimit, limits.FileBytes);
        if (input.File.Length > ceiling)
            return Problem(statusCode: 413, title: $"CAD originals may contain at most {ceiling} bytes.");
        var filename = FeatureDocumentsController.SafeFilename(input.File.FileName);
        if (filename is null || input.File.Length == 0 || Request.Form.Files.Count != 1)
            return Problem(statusCode: 400, title: "Supply one named CAD file.");

        var bytes = new byte[(int)input.File.Length];
        await using var stream = input.File.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, token);
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        var type = extension switch
        {
            ".dwg" when bytes.Length > 128 && DwgVersion().IsMatch(Encoding.ASCII.GetString(bytes,0,6)) => "image/vnd.dwg",
            ".dxf" when HasDxfSections(bytes) => "image/vnd.dxf",
            _ => null
        };
        if (type is null) return Problem(statusCode: 415, title: "Upload a supported ASCII DXF or DWG original.");

        var title = string.IsNullOrWhiteSpace(input.Title) ? Path.GetFileNameWithoutExtension(filename) : input.Title.Trim();
        try
        {
            var receipt = await intake.UploadAsync(new(null,input.LayerId,input.ScopeId,features,input.Area,
                input.Reason.Trim(),input.ExpectedVersion,input.RootId), documentId, actor, title,
                new(key.Value,filename,type,bytes), token);
            if (receipt.TicketId is Guid ticket) await signals.ChangedAsync(ticket);
            await signals.NotifyActivityAsync(new(actor, "planning_source_uploaded",
                $"Planning CAD source uploaded: {title}",
                $"تم رفع مصدر تخطيط (CAD) جديد: {title}",
                "/workspace/editor", input.LayerId, input.ScopeId,
                features.Length > 0 ? features[0] : null, null, nameof(AccessAction.ProposeEdit)));
            return CreatedAtRoute(nameof(TicketsController.Ticket), new { ticketId = receipt.TicketId }, receipt);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (IntakeCapacityException)
        {
            return Problem(statusCode: 507, title: "The official source storage quota has been reached.");
        }
        catch (IntakeDestinationException)
        {
            return Problem(statusCode: 422, title: "No authorized storage destination is available for this upload.");
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege) { return Forbid(); }
        catch (PostgresException error) when (input.Area is not null && error.SqlState is "XX000" or "23514")
        {
            return Problem(statusCode: 422, title: "The work area is invalid or empty.");
        }
        catch (Exception error) when (error is UploadKeyConflictException or IntakeRevisionConflictException)
        {
            return Problem(statusCode: 409, title: "The upload request or expected source version conflicts with an existing version.");
        }
    }

    private static bool IsPolygon(string area)
    {
        try
        {
            using var value = JsonDocument.Parse(area, new JsonDocumentOptions { MaxDepth = 8 });
            return value.RootElement.ValueKind == JsonValueKind.Object
                && value.RootElement.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                && type.GetString() is "Polygon" or "MultiPolygon"
                && value.RootElement.TryGetProperty("coordinates", out var coordinates)
                && coordinates.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
    }

    private static bool HasDxfSections(byte[] bytes)
    {
        if (bytes.AsSpan().Contains((byte)0)) return false;
        var header = Encoding.Latin1.GetString(bytes,0,Math.Min(16_384,bytes.Length));
        var end = Encoding.Latin1.GetString(bytes,Math.Max(0,bytes.Length-256),Math.Min(256,bytes.Length));
        return DxfStart().IsMatch(header) && DxfEnd().IsMatch(end);
    }

    [GeneratedRegex("^AC(?:101[2458]|102[147]|1032)$", RegexOptions.CultureInvariant)]
    private static partial Regex DwgVersion();
    [GeneratedRegex(@"(?m)^[ \t]*0[ \t]*\r?\nSECTION[ \t]*\r?$", RegexOptions.CultureInvariant)]
    private static partial Regex DxfStart();
    [GeneratedRegex(@"(?m)^[ \t]*0[ \t]*\r?\nEOF\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex DxfEnd();
}
