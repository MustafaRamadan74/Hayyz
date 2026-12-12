using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record CadReferenceUpload(IFormFile File, Guid ScopeId, [Required, StringLength(80)] string LayerId,
    [Range(1, 999999)] int? SourceSrid, [RegularExpression("m|mm|cm|ft|in|deg")] string? Units);

public sealed record CadLinework(Guid ScopeId, [Required, StringLength(80)] string LayerId,
    [Required, StringLength(150000)] string Wkt);

public sealed record CadLibraryItem(
    Guid DocumentId,
    int VersionNo,
    Guid? TicketId,
    string Title,
    string OriginalFilename,
    string FileExtension,
    int SizeBytes,
    DateTimeOffset UploadedAt,
    string UploadedBy,
    bool IsMaster,
    bool IsLinked,
    string[] LinkedParcels);

[ApiController]
[Route("api/v1/cad/references")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CadReferencesController(AccessCatalog access, IHttpClientFactory clients, TicketWork work,
    ACUDDbContext db, IConfiguration configuration) : ControllerBase
{
    private const int MaxSupportedFileBytes = 250 * 1024 * 1024;
    private const int RequestLimit = MaxSupportedFileBytes + 64 * 1024;

    private int MaxCadMb => Math.Clamp(
        configuration.GetValue<int?>("ACUD:MaxCadUploadMb")
            ?? configuration.GetValue<int?>("ACUD_MAX_CAD_MB")
            ?? 250,
        8, 250);

    private long MaxCadBytes => (long)MaxCadMb * 1024 * 1024;

    [HttpPost("polygonize")]
    [RequestSizeLimit(200_000)]
    public async Task<IActionResult> Polygonize(CadLinework input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await access.AllowsLayerScopeAsync(actor, input.LayerId, input.ScopeId, AccessAction.ProposeEdit, token))
            return Forbid();

        NetTopologySuite.Geometries.Geometry linework;
        try { linework = new NetTopologySuite.IO.WKTReader().Read(input.Wkt); }
        catch (NetTopologySuite.IO.ParseException) { return BadRequest(); }
        if (linework is not NetTopologySuite.Geometries.MultiLineString || linework.NumPoints is < 4 or > 5000
            || linework.Coordinates.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y)
                || Math.Abs(point.X) > 10_000_000 || Math.Abs(point.Y) > 10_000_000))
            return BadRequest();

        var wkt = await db.Database.SqlQuery<string>($"""
            SELECT public.ST_AsText(shape) AS "Value" FROM (
                SELECT public.ST_Multi(public.ST_CollectionExtract(public.ST_MakeValid(
                    public.ST_BuildArea(public.ST_Node(public.ST_GeomFromText({linework.AsText()},22992)))),3)) AS shape
            ) area WHERE NOT public.ST_IsEmpty(shape) AND public.ST_Area(shape) >= 0.1
            """).SingleOrDefaultAsync(token);
        return wkt is null ? Problem(statusCode: 422, title: "The selection does not enclose an area.") : Ok(new { wkt });
    }

    [HttpGet("library")]
    public async Task<ActionResult<List<CadLibraryItem>>> Library([FromQuery] Guid? featureId = null, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        var grants = await access.ListAsync(actor, token);
        if (!grants.Any(g => g.Action is nameof(AccessAction.ProposeEdit) or nameof(AccessAction.View) or nameof(AccessAction.ReadSource)))
            return Forbid();

        var items = await db.Database.SqlQuery<CadLibraryItem>($"""
            SELECT
                d.document_id AS "DocumentId",
                v.version_no AS "VersionNo",
                ts.ticket_id AS "TicketId",
                coalesce(nullif(btrim(d.title), ''), v.original_filename) AS "Title",
                v.original_filename AS "OriginalFilename",
                lower(coalesce(nullif(btrim(d.file_extension), ''), substring(v.original_filename FROM '\.[^.]+$'))) AS "FileExtension",
                v.size_bytes AS "SizeBytes",
                v.uploaded_at AS "UploadedAt",
                coalesce(u."UserName", 'planning01') AS "UploadedBy",
                coalesce(d.is_master, d.context = 'planning' AND NOT EXISTS (
                    SELECT 1 FROM operations.ticket_features tf WHERE tf.ticket_id = ts.ticket_id
                )) AS "IsMaster",
                CASE WHEN {featureId}::uuid IS NOT NULL AND (
                    EXISTS (SELECT 1 FROM docs.feature_documents fd WHERE fd.document_id = d.document_id AND fd.feature_id = {featureId})
                    OR EXISTS (SELECT 1 FROM operations.ticket_features tf WHERE tf.ticket_id = ts.ticket_id AND tf.feature_id = {featureId})
                ) THEN true ELSE false END AS "IsLinked",
                coalesce((
                    SELECT array_agg(DISTINCT coalesce(fr.label, left(fid::text, 8)) ORDER BY coalesce(fr.label, left(fid::text, 8)))
                    FROM (
                        SELECT fd.feature_id AS fid FROM docs.feature_documents fd WHERE fd.document_id = d.document_id
                        UNION
                        SELECT tf.feature_id AS fid FROM operations.ticket_features tf WHERE tf.ticket_id = ts.ticket_id
                    ) linked
                    LEFT JOIN catalog.feature_read fr ON fr.feature_id = linked.fid
                ), ARRAY[]::text[]) AS "LinkedParcels"
            FROM docs.documents d
            JOIN docs.document_versions v ON v.document_id = d.document_id AND v.version_no = d.last_version
            LEFT JOIN auth.users u ON u."Id" = v.uploaded_by
            LEFT JOIN operations.ticket_sources ts ON ts.document_id = v.document_id AND ts.version_no = v.version_no
            WHERE d.context IN ('planning', 'feature')
              AND (lower(v.original_filename) LIKE '%.dxf' OR lower(v.original_filename) LIKE '%.dwg')
              AND operations.version_available(d.document_id, v.version_no)
              AND (
                  (d.context = 'planning' AND (
                      ts.ticket_id IS NULL
                      OR operations.can_open(ts.ticket_id, {actor})
                      OR EXISTS (
                          SELECT 1 FROM auth.effective_grants g
                          WHERE g.user_id = {actor} AND g.layer_id = 'cp_parcel'
                            AND g.action IN ('ProposeEdit', 'ReadSource', 'UploadPlanningSource', 'Review')
                      )
                  ))
                  OR (d.context = 'feature' AND EXISTS (
                      SELECT 1 FROM docs.feature_documents fd
                      JOIN gis.feature_registry f USING (feature_id)
                      WHERE fd.document_id = d.document_id AND NOT f.archived
                        AND docs.feature_has_grant(f.feature_id, {actor}, 'View')
                  ))
              )
            ORDER BY "IsLinked" DESC, v.uploaded_at DESC, d.created_at DESC
            LIMIT 200
            """).ToListAsync(token);

        return items;
    }

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestLimit, ValueCountLimit = 6)]
    public async Task<IActionResult> Preview([FromForm] CadReferenceUpload input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await access.AllowsLayerScopeAsync(actor, input.LayerId, input.ScopeId, AccessAction.View, token)
            || !await access.AllowsLayerScopeAsync(actor, input.LayerId, input.ScopeId, AccessAction.ProposeEdit, token))
            return Forbid();

        if (input.File.Length <= 0 || input.File.Length > MaxCadBytes || Request.Form.Files.Count != 1)
            return Problem(statusCode: 413, title: $"Upload one drawing of at most {MaxCadMb} MiB.");
        var extension = Path.GetExtension(input.File.FileName).ToLowerInvariant();
        if (extension is not (".dxf" or ".dwg"))
            return Problem(statusCode: 400, title: "Choose an ASCII DXF or AutoCAD DWG (AC1015–AC1032) drawing.");
        return await DecodeAsync(input.File.OpenReadStream(), input.File.Length, extension, input.SourceSrid, input.Units, token);
    }

    [HttpPost("/api/v1/tickets/{ticketId:guid}/sources/{documentId:guid}/versions/{version:int:min(1)}/cad-preview")]
    public async Task<IActionResult> PreviewStored(Guid ticketId, Guid documentId, int version,
        [FromQuery, Range(1, 999999)] int? sourceSrid,
        [FromQuery, RegularExpression("m|mm|cm|ft|in|deg")] string? units, CancellationToken token)
    {
        var source = await work.DownloadAsync(ticketId, documentId, version, SessionAuthentication.UserId(User), token);
        if (source is null) return NotFound();
        var extension = Path.GetExtension(source.OriginalFilename).ToLowerInvariant();
        if (extension is not (".dxf" or ".dwg") || source.Content.Length > MaxCadBytes)
            return Problem(statusCode: 422, title: "The original is available, but this version cannot be previewed.");
        return await DecodeAsync(new MemoryStream(source.Content, writable: false), source.Content.Length,
            extension, sourceSrid, units, token);
    }

    [HttpPost("{documentId:guid}/{version:int:min(1)}/preview")]
    public async Task<IActionResult> PreviewLibraryItem(Guid documentId, int version,
        [FromQuery, Range(1, 999999)] int? sourceSrid,
        [FromQuery, RegularExpression("m|mm|cm|ft|in|deg")] string? units, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        var source = await db.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.content AS "Content"
            FROM docs.documents d
            JOIN docs.document_versions v ON v.document_id = d.document_id AND v.version_no = {version}
            LEFT JOIN operations.ticket_sources ts ON ts.document_id = v.document_id AND ts.version_no = v.version_no
            WHERE d.document_id = {documentId}
              AND operations.version_available(d.document_id, v.version_no)
              AND (
                  (d.context = 'planning' AND (
                      ts.ticket_id IS NULL
                      OR operations.can_open(ts.ticket_id, {actor})
                      OR EXISTS (
                          SELECT 1 FROM auth.effective_grants g
                          WHERE g.user_id = {actor} AND g.layer_id = 'cp_parcel'
                            AND g.action IN ('ProposeEdit', 'ReadSource', 'UploadPlanningSource', 'Review')
                      )
                  ))
                  OR (d.context = 'feature' AND EXISTS (
                      SELECT 1 FROM docs.feature_documents fd
                      JOIN gis.feature_registry f USING (feature_id)
                      WHERE fd.document_id = d.document_id AND NOT f.archived
                        AND docs.feature_has_grant(f.feature_id, {actor}, 'View')
                  ))
              )
            LIMIT 1
            """).SingleOrDefaultAsync(token);

        if (source is null) return NotFound();
        var extension = Path.GetExtension(source.OriginalFilename).ToLowerInvariant();
        if (extension is not (".dxf" or ".dwg") || source.Content.Length > MaxCadBytes)
            return Problem(statusCode: 422, title: "This CAD reference cannot be previewed directly.");
        return await DecodeAsync(new MemoryStream(source.Content, writable: false), source.Content.Length,
            extension, sourceSrid, units, token);
    }

    private async Task<IActionResult> DecodeAsync(Stream payload, long length, string extension, int? sourceSrid,
        string? units, CancellationToken token)
    {
        await using var source = payload;
        if (sourceSrid.HasValue != (units is not null))
            return Problem(statusCode: 400, title: "Specify both the source EPSG code and drawing units.");

        using var client = clients.CreateClient("shapefile-reader");
        if (client.BaseAddress is null) return Problem(statusCode: 503, title: "CAD reader is unavailable.");
        var path = QueryHelpers.AddQueryString("cad", new Dictionary<string, string?>
        {
            ["format"] = extension[1..],
            ["srid"] = sourceSrid?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["units"] = units
        });

        try
        {
            using var file = new StreamContent(source);
            file.Headers.ContentLength = length;
            using var response = await client.PostAsync(path, file, token);
            if (response.IsSuccessStatusCode)
                return File(await response.Content.ReadAsByteArrayAsync(token), "application/json");
            if ((int)response.StatusCode >= 500) return Problem(statusCode: 503, title: "CAD reader is busy or unavailable.");
            var problem = await response.Content.ReadFromJsonAsync<CadReaderProblem>(cancellationToken: token);
            return Problem(statusCode: 422, title: problem?.Message ?? "The drawing could not be decoded.");
        }
        catch (HttpRequestException) { return Problem(statusCode: 503, title: "CAD reader is unavailable."); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Problem(statusCode: 504, title: "CAD decoding timed out. Export a smaller drawing.");
        }
    }

    private sealed record CadReaderProblem(string Message);
}
