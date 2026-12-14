using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Api.Controllers;

public sealed record PlanningSourceUpload(
    IFormFile File,
    Guid? ScopeId,
    [StringLength(80)] string LayerId = "cp_parcel",
    [Required, StringLength(4000)] string Reason = "Planning source upload",
    [StringLength(240)] string? Title = null,
    [StringLength(48_000)] string? Area = null,
    [MaxLength(50)] Guid[]? FeatureIds = null,
    [Range(1, int.MaxValue)] int? ExpectedVersion = null,
    [StringLength(63)] string? RootId = null,
    [StringLength(24)] string? UploadScope = null);

public sealed record PlanningSourceListItem(
    Guid DocumentId,
    int VersionNo,
    Guid? TicketId,
    string Title,
    string OriginalFilename,
    string FileExtension,
    string ContentType,
    int SizeBytes,
    string UploadedBy,
    DateTimeOffset UploadedAt,
    bool IsMaster,
    Guid[] FeatureIds,
    string[] ParcelLabels);

[ApiController]
[Route("api/v1/planning/sources")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed partial class PlanningSourcesController(
    AccessCatalog access,
    OfficialIntake intake,
    ACUDDbContext db,
    WorkSignals signals) : ControllerBase
{
    private const int FileLimit = 250 * 1024 * 1024;
    private const int RequestLimit = FileLimit + 64 * 1024;

    private static readonly Dictionary<string, string> ExtraProjectMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".shp"] = "application/x-shapefile",
        [".shx"] = "application/x-shapefile-shx",
        [".dbf"] = "application/dbase",
        [".prj"] = "text/plain",
        [".cpg"] = "text/plain",
        [".gdb"] = "application/vnd.esri.filegdb",
        [".geojson"] = "application/geo+json",
        [".json"] = "application/json",
        [".gpkg"] = "application/geopackage+sqlite3",
        [".kml"] = "application/vnd.google-earth.kml+xml",
        [".kmz"] = "application/vnd.google-earth.kmz",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".rar"] = "application/vnd.rar",
        [".7z"] = "application/x-7z-compressed",
        [".tar"] = "application/x-tar",
        [".gz"] = "application/gzip",
    };

    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public async Task<ActionResult<List<PlanningSourceListItem>>> List(CancellationToken token)
    {
        var actor = Actor;
        var grants = await access.ListAsync(actor, token);
        if (!grants.Any(g => g.Action is nameof(AccessAction.UploadPlanningSource) or nameof(AccessAction.ReadSource) or nameof(AccessAction.View)))
            return Forbid();

        var items = await db.Database.SqlQuery<PlanningSourceListItem>($"""
            SELECT
                d.document_id AS "DocumentId",
                v.version_no AS "VersionNo",
                ts.ticket_id AS "TicketId",
                coalesce(nullif(btrim(d.title), ''), v.original_filename) AS "Title",
                v.original_filename AS "OriginalFilename",
                coalesce(nullif(btrim(d.file_extension), ''), lower(coalesce(substring(v.original_filename FROM '\.[^.]+$'), ''))) AS "FileExtension",
                v.content_type AS "ContentType",
                v.size_bytes AS "SizeBytes",
                coalesce(u."UserName", 'planning01') AS "UploadedBy",
                v.uploaded_at AS "UploadedAt",
                coalesce(
                    d.is_master,
                    NOT EXISTS (SELECT 1 FROM operations.ticket_features tf WHERE tf.ticket_id = ts.ticket_id)
                ) AS "IsMaster",
                coalesce((
                    SELECT array_agg(tf.feature_id ORDER BY tf.feature_id)
                    FROM operations.ticket_features tf
                    WHERE tf.ticket_id = ts.ticket_id
                ), ARRAY[]::uuid[]) AS "FeatureIds",
                coalesce((
                    SELECT array_agg(coalesce(f.label, left(tf.feature_id::text, 8)) ORDER BY coalesce(f.label, tf.feature_id::text))
                    FROM operations.ticket_features tf
                    LEFT JOIN catalog.feature_read f USING (feature_id)
                    WHERE tf.ticket_id = ts.ticket_id
                ), ARRAY[]::text[]) AS "ParcelLabels"
            FROM docs.documents d
            JOIN docs.document_versions v ON v.document_id = d.document_id AND v.version_no = d.last_version
            LEFT JOIN auth.users u ON u."Id" = v.uploaded_by
            LEFT JOIN operations.ticket_sources ts ON ts.document_id = v.document_id AND ts.version_no = v.version_no
            LEFT JOIN operations.tickets t ON t.ticket_id = ts.ticket_id
            WHERE d.context = 'planning'
              AND operations.version_available(v.document_id, v.version_no)
              AND (
                  t.ticket_id IS NULL
                  OR operations.can_open(t.ticket_id, {actor})
                  OR EXISTS (
                      SELECT 1 FROM auth.effective_grants g
                      WHERE g.user_id = {actor}
                        AND g.layer_id = coalesce(t.layer_id, 'cp_parcel')
                        AND g.action IN ('ReadSource', 'UploadPlanningSource', 'ProposeEdit', 'Review')
                  )
              )
            ORDER BY v.uploaded_at DESC, d.created_at DESC
            LIMIT 250
            """).ToListAsync(token);

        return items;
    }

    [HttpGet("{documentId:guid}/versions/{version:int:min(1)}/download")]
    public Task<IActionResult> Download(Guid documentId, int version, CancellationToken token) =>
        ServePlanningFileAsync(documentId, version, download: true, token);

    [HttpGet("{documentId:guid}/versions/{version:int:min(1)}/preview")]
    public Task<IActionResult> Preview(Guid documentId, int version, CancellationToken token) =>
        ServePlanningFileAsync(documentId, version, download: false, token);

    [HttpGet("{documentId:guid}/versions/{version:int:min(1)}/inspect")]
    public async Task<IActionResult> Inspect(Guid documentId, int version, CancellationToken token)
    {
        var file = await ReadAccessibleVersionAsync(documentId, version, token);
        if (file is null) return NotFound();
        var filename = FeatureDocumentsController.SafeFilename(file.OriginalFilename) ?? "document";
        return Ok(await FeatureDocumentsController.InspectContentAsync(filename, file.ContentType, file.Content, token));
    }

    [HttpPost]
    [HttpPost("{documentId:guid}/versions")]
    [IgnoreAntiforgeryToken]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestLimit, ValueCountLimit = 60)]
    public async Task<ActionResult<IntakeReceipt>> Upload(
        [FromRoute] Guid? documentId,
        [FromHeader(Name = "Idempotency-Key"), Required] Guid? key,
        [FromForm] PlanningSourceUpload input,
        CancellationToken token)
    {
        var actor = Actor;
        var layerId = string.IsNullOrWhiteSpace(input.LayerId) ? "cp_parcel" : input.LayerId.Trim();
        var grants = await access.ListAsync(actor, token);
        var resolvedScope = input.ScopeId is Guid explicitScope && explicitScope != Guid.Empty
            ? explicitScope
            : grants.Where(g => g.LayerId == layerId && g.Action == nameof(AccessAction.UploadPlanningSource))
                .Select(g => g.ScopeId)
                .FirstOrDefault();

        if (resolvedScope == Guid.Empty
            || !await access.AllowsLayerScopeAsync(actor, layerId, resolvedScope, AccessAction.View, token)
            || !await access.AllowsLayerScopeAsync(actor, layerId, resolvedScope, AccessAction.UploadPlanningSource, token))
            return Forbid();

        var isExplicitMaster = string.Equals(input.UploadScope, "master", StringComparison.OrdinalIgnoreCase)
            || string.Equals(input.UploadScope, "all_lands", StringComparison.OrdinalIgnoreCase);
        var isExplicitParcel = string.Equals(input.UploadScope, "parcel", StringComparison.OrdinalIgnoreCase);
        var features = isExplicitMaster ? [] : (input.FeatureIds ?? []).Distinct().Order().ToArray();
        var area = isExplicitMaster ? null : input.Area;

        if (key is null || key == Guid.Empty || string.IsNullOrWhiteSpace(input.Reason)
            || (isExplicitParcel && features.Length == 0 && area is null)
            || (documentId is not null && input.ExpectedVersion is null))
            return Problem(statusCode: 400, title: "Supply an upload key, reason, and select parcels when uploading in parcel mode.");

        if (area is not null && !IsPolygon(area))
            return Problem(statusCode: 400, title: "Supply a Polygon or MultiPolygon in EPSG:22992.");
        if (input.File.Length > FileLimit)
            return Problem(statusCode: 413, title: $"Planning source files may contain at most {FileLimit / (1024 * 1024)} MiB.");

        var filename = FeatureDocumentsController.SafeFilename(input.File.FileName);
        if (filename is null || input.File.Length == 0 || Request.Form.Files.Count != 1)
            return Problem(statusCode: 400, title: "Supply one named file.");

        var extension = Path.GetExtension(filename).ToLowerInvariant();
        if ((extension is ".dwg" or ".dxf") && !await db.UserRoles
            .AnyAsync(role => role.UserId == actor && db.Roles.Any(r => r.Id == role.RoleId && r.Name == "Planning Sector Engineer"), token))
            return Forbid();

        var bytes = new byte[(int)input.File.Length];
        await using var stream = input.File.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, token);

        var type = ValidatePlanningMediaType(filename, extension, bytes);
        if (type is null)
            return Problem(statusCode: 415, title: "Unsupported or corrupted file format for planning source.");

        var title = string.IsNullOrWhiteSpace(input.Title) ? filename : input.Title.Trim();
        try
        {
            var receipt = await intake.UploadAsync(
                new(null, layerId, resolvedScope, features, area, input.Reason.Trim(), input.ExpectedVersion, input.RootId),
                documentId,
                actor,
                title,
                new(key.Value, filename, type, bytes),
                token);
            if (receipt.TicketId is Guid ticket) await signals.ChangedAsync(ticket);
            await signals.NotifyActivityAsync(new(
                actor,
                "planning_source_uploaded",
                $"Planning source uploaded: {title}",
                $"تم رفع ملف تخطيط جديد: {title}",
                receipt.TicketId is Guid submitted ? $"/workspace/planning?ticket={submitted}" : "/workspace/review",
                layerId,
                resolvedScope,
                features.Length > 0 ? features[0] : null,
                null,
                nameof(AccessAction.Review)));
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
        catch (PostgresException error) when (area is not null && error.SqlState is "XX000" or "23514")
        {
            return Problem(statusCode: 422, title: "The work area is invalid or empty.");
        }
        catch (Exception error) when (error is UploadKeyConflictException or IntakeRevisionConflictException)
        {
            return Problem(statusCode: 409, title: "The upload request or expected source version conflicts with an existing version.");
        }
    }

    private async Task<DocumentContent?> ReadAccessibleVersionAsync(Guid documentId, int version, CancellationToken token)
    {
        var actor = Actor;
        return await db.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.content AS "Content"
            FROM docs.documents d
            JOIN docs.document_versions v ON v.document_id = d.document_id AND v.version_no = {version}
            LEFT JOIN operations.ticket_sources ts ON ts.document_id = v.document_id AND ts.version_no = v.version_no
            LEFT JOIN operations.tickets t ON t.ticket_id = ts.ticket_id
            WHERE d.document_id = {documentId}
              AND d.context = 'planning'
              AND operations.version_available(v.document_id, v.version_no)
              AND (
                  v.uploaded_by = {actor}
                  OR (t.ticket_id IS NOT NULL AND operations.can_open(t.ticket_id, {actor}))
                  OR EXISTS (
                      SELECT 1 FROM auth.effective_grants g
                      WHERE g.user_id = {actor}
                        AND g.layer_id = coalesce(t.layer_id, 'cp_parcel')
                        AND g.action IN ('ReadSource', 'UploadPlanningSource', 'ProposeEdit', 'Review')
                  )
              )
            LIMIT 1
            """).SingleOrDefaultAsync(token);
    }

    private async Task<IActionResult> ServePlanningFileAsync(Guid documentId, int version, bool download, CancellationToken token)
    {
        var file = await ReadAccessibleVersionAsync(documentId, version, token);
        if (file is null) return NotFound();
        var filename = FeatureDocumentsController.SafeFilename(file.OriginalFilename) ?? "document";
        var ext = Path.GetExtension(filename).ToLowerInvariant();
        var mediaType = ValidatePlanningMediaType(filename, ext, file.Content)
            ?? (string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType);
        Response.Headers.XContentTypeOptions = "nosniff";
        if (download)
            return File(file.Content, mediaType, filename);
        Response.Headers.ContentType = mediaType;
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(filename);
        Response.Headers.ContentDisposition = disposition.ToString();
        return File(file.Content, mediaType);
    }

    private static string? ValidatePlanningMediaType(string filename, string extension, ReadOnlySpan<byte> bytes)
    {
        if (extension == ".dwg")
            return bytes.Length > 32 && DwgVersion().IsMatch(Encoding.ASCII.GetString(bytes[..6])) ? "image/vnd.dwg" : null;
        if (extension == ".dxf")
            return HasDxfSections(bytes) ? "image/vnd.dxf" : null;
        if (FeatureDocumentsController.ValidatedMediaType(filename, bytes) is { } standard)
            return standard;
        return ExtraProjectMimeTypes.TryGetValue(extension, out var mime) && bytes.Length > 0 ? mime : null;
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

    private static bool HasDxfSections(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Contains((byte)0)) return false;
        var header = Encoding.Latin1.GetString(bytes[..Math.Min(16_384, bytes.Length)]);
        var end = Encoding.Latin1.GetString(bytes[Math.Max(0, bytes.Length - 256)..]);
        return DxfStart().IsMatch(header) && DxfEnd().IsMatch(end);
    }

    [GeneratedRegex("^AC(?:101[2458]|102[147]|1032|10)", RegexOptions.CultureInvariant)]
    private static partial Regex DwgVersion();
    [GeneratedRegex(@"(?m)^[ \t]*0[ \t]*\r?\nSECTION[ \t]*\r?$", RegexOptions.CultureInvariant)]
    private static partial Regex DxfStart();
    [GeneratedRegex(@"(?m)^[ \t]*0[ \t]*\r?\nEOF\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex DxfEnd();
}
