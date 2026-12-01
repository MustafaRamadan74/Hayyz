using System.ComponentModel.DataAnnotations;
using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Hayyiz.Api.Controllers;

public sealed record CadReferenceUpload(IFormFile File, Guid ScopeId, [Required, StringLength(80)] string LayerId,
    [Range(1, 999999)] int? SourceSrid, [RegularExpression("m|mm|cm|ft|in|deg")] string? Units);

[ApiController]
[Route("api/v1/cad/references")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CadReferencesController(AccessCatalog access, IHttpClientFactory clients) : ControllerBase
{
    private const int FileLimit = 8 * 1024 * 1024;
    private const int RequestLimit = FileLimit + 64 * 1024;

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

        if (input.File.Length is <= 0 or > FileLimit || Request.Form.Files.Count != 1)
            return Problem(statusCode: 413, title: "Upload one drawing of at most 8 MiB.");
        var extension = Path.GetExtension(input.File.FileName).ToLowerInvariant();
        if (extension is not (".dxf" or ".dwg"))
            return Problem(statusCode: 400, title: "Choose an ASCII DXF or DWG R2000 drawing.");
        if (input.SourceSrid.HasValue != (input.Units is not null))
            return Problem(statusCode: 400, title: "Specify both the source EPSG code and drawing units.");

        using var client = clients.CreateClient("shapefile-reader");
        if (client.BaseAddress is null) return Problem(statusCode: 503, title: "CAD reader is unavailable.");
        var path = QueryHelpers.AddQueryString("cad", new Dictionary<string, string?>
        {
            ["format"] = extension[1..],
            ["srid"] = input.SourceSrid?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["units"] = input.Units
        });

        try
        {
            using var file = new StreamContent(input.File.OpenReadStream());
            file.Headers.ContentLength = input.File.Length;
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
