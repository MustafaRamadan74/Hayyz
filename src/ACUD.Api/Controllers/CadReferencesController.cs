using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace ACUD.Api.Controllers;

public sealed record CadReferenceUpload(IFormFile File, Guid ScopeId, [Required, StringLength(80)] string LayerId,
    [Range(1, 999999)] int? SourceSrid, [RegularExpression("m|mm|cm|ft|in|deg")] string? Units);

[ApiController]
[Route("api/v1/cad/references")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CadReferencesController(AccessCatalog access, IHttpClientFactory clients, TicketWork work,
    IConfiguration configuration) : ControllerBase
{
    private const int MaxSupportedFileBytes = 100 * 1024 * 1024;
    private const int RequestLimit = MaxSupportedFileBytes + 64 * 1024;

    private int MaxCadMb => Math.Clamp(
        configuration.GetValue<int?>("ACUD:MaxCadUploadMb")
            ?? configuration.GetValue<int?>("ACUD_MAX_CAD_MB")
            ?? 35,
        8, 100);

    private long MaxCadBytes => (long)MaxCadMb * 1024 * 1024;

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
