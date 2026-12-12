
using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;

namespace ACUD.Api.Controllers;

public sealed record UploadShapefile(IFormFile File,Guid ScopeId,[Required,StringLength(80)] string AuthorityLayerId,
    [StringLength(80)] string? TargetLayerId,[StringLength(32)] string? LayerKey,[StringLength(100)] string? LayerName,
    [StringLength(7)] string? Stroke,bool InheritReaders,bool ReplaceMatching=false);
public sealed record DecodeShapefile([Range(1,int.MaxValue)] int Revision,[Range(1,999999)] int? SourceSrid,
    [StringLength(25)] string? Encoding,[StringLength(100)] string? LayerName=null);
public sealed record SubmitShapefile([Range(1,int.MaxValue)] int Revision);
public sealed record RetryShapefile(Guid ClientJobId);

[ApiController]
[Route("api/v1/imports")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class ShapefileImportsController(ShapefileImports staging,AccessCatalog access,IHttpClientFactory clients,
    WorkSignals signals, UserManager<ACUDUser> users) : ControllerBase
{
    private const int FileLimit = 250 * 1024 * 1024;
    private const int RequestLimit = FileLimit + 64 * 1024;
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public Task<List<ImportSummary>> List([FromQuery,Range(1,10000)] int page=1,CancellationToken token=default) =>
        staging.ListAsync(Actor,page,token);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ImportSummary>> Read(Guid id,CancellationToken token) =>
        await staging.FindAsync(Actor,id,token) is { } status ? status : NotFound();

    [HttpGet("{id:guid}/rows")]
    public async Task<ActionResult<List<ImportPreviewRow>>> Rows(Guid id,[FromQuery,Range(1,1000)] int page=1,
        [FromQuery,Range(1,30)] int pageSize=20,CancellationToken token=default) =>
        await staging.FindAsync(Actor,id,token) is not null
            ? await staging.RowsAsync(Actor,id,page,pageSize,token) : NotFound();

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".shp", ".gdb", ".dwg", ".dxf", ".geojson", ".json", ".gpkg", ".kml", ".kmz"
    };

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit=RequestLimit,ValueCountLimit=10)]
    [ProducesResponseType<ImportSummary>(StatusCodes.Status201Created)]
    public Task<IActionResult> Upload([FromForm] UploadShapefile input,
        [FromHeader(Name="Idempotency-Key"),Required] Guid? key,CancellationToken token) => ExecuteAsync(async () =>
    {
        var name = Path.GetFileName(input.File.FileName.Replace('\\','/'));
        if (input.File.Length is <=0 or >FileLimit || Request.Form.Files.Count!=1)
            return Problem(statusCode:413,title:"Upload one spatial file or archive (.zip, .rar, .shp, .gdb, .dwg, .dxf, .geojson, .gpkg, .kml, .kmz) of at most 250 MiB.");
        var ext = Path.GetExtension(name);
        if (name.Length is <5 or >240 || name.Any(char.IsControl) || !AllowedExtensions.Contains(ext))
            return Problem(statusCode:400,title:"Supply a supported spatial file (.zip, .rar, .shp, .gdb, .dwg, .dxf, .geojson, .gpkg, .kml, or .kmz).");
        if (!await access.AllowsLayerScopeAsync(Actor,input.AuthorityLayerId,input.ScopeId,AccessAction.View,token)
            || !await access.AllowsLayerScopeAsync(Actor,input.AuthorityLayerId,input.ScopeId,AccessAction.ProposeEdit,token))
            return Forbid();
        if (ext.ToLowerInvariant() is ".dwg" or ".dxf")
        {
            var account = await users.GetUserAsync(User);
            if (account is null || !await users.IsInRoleAsync(account, "Planning Sector Engineer")) return Forbid();
        }
        var bytes = new byte[(int)input.File.Length];
        await using (var file = input.File.OpenReadStream()) await file.ReadExactlyAsync(bytes,token);
        var target = new ImportTarget(input.ScopeId,input.AuthorityLayerId,input.TargetLayerId,
            input.LayerKey,input.LayerName?.Trim(),input.Stroke,input.InheritReaders,input.ReplaceMatching);
        var id = await staging.StartAsync(Actor,key!.Value,name,bytes,target,token);
        return CreatedAtAction(nameof(Read),new { id },await staging.FindAsync(Actor,id,token));
    });

    [HttpPost("{id:guid}/decode")]
    public Task<IActionResult> Decode(Guid id,DecodeShapefile input,CancellationToken token) => ExecuteAsync(async () =>
    {
        var source = await staging.SourceAsync(Actor,id,token);
        if (source is null) return NotFound();
        if (source.Revision!=input.Revision) return Problem(statusCode:409,title:"The staging revision changed.");
        if (input.SourceSrid is int supplied && !await staging.HasProjectionAsync(supplied,token))
            return Problem(statusCode:400,title:"The selected EPSG code is unavailable in PostGIS.");
        var meta = await staging.FindAsync(Actor,id,token);

        using var client = clients.CreateClient("shapefile-reader");
        if (client.BaseAddress is null) return Problem(statusCode:503,title:"Spatial archive reader is unavailable.");
        var path = "decode?srid=" + input.SourceSrid + "&encoding=" + Uri.EscapeDataString(input.Encoding ?? "")
            + "&layer=" + Uri.EscapeDataString(input.LayerName ?? "")
            + "&filename=" + Uri.EscapeDataString(meta?.Filename ?? "");
        using var data = new ByteArrayContent(source.Content);
        using var response = await client.PostAsync(path,data,token);
        if ((int)response.StatusCode>=500) return Problem(statusCode:503,title:"Spatial archive reader is busy or unavailable.");
        DecodedShapefile? decoded = null;
        string? error = null;
        if (response.IsSuccessStatusCode)
        {
            decoded = await response.Content.ReadFromJsonAsync<DecodedShapefile>(cancellationToken:token);
            if (decoded is null || decoded.Total is <1 or >10000 || (decoded.Rows.Length>0 && decoded.Rows.Length!=decoded.Total))
                return Problem(statusCode:502,title:"Spatial archive reader returned an incomplete result.");
            if (decoded.SourceSrid is int srid && !await staging.HasProjectionAsync(srid,token))
                decoded = decoded with { SourceSrid=null, Rows=[] };
        }
        else
        {
            var problem = await response.Content.ReadFromJsonAsync<ReaderProblem>(cancellationToken:token);
            error = problem?.Message ?? "The ZIP archive could not be decoded.";
        }
        await staging.StoreDecodeAsync(Actor,id,input.Revision,decoded,error,token);
        return Ok(await staging.FindAsync(Actor,id,token));
    });

    [HttpPut("{id:guid}/mapping")]
    [RequestSizeLimit(32 * 1024)]
    public Task<IActionResult> Mapping(Guid id,ImportMapping input,CancellationToken token) => ExecuteAsync(async () =>
    {
        await staging.ConfigureAsync(Actor,id,input,token);
        return Ok(await staging.FindAsync(Actor,id,token));
    });

    [HttpPost("{id:guid}/submit")]
    public Task<IActionResult> Submit(Guid id,SubmitShapefile input,CancellationToken token) => ExecuteAsync(async () =>
    {
        await staging.SubmitAsync(Actor,id,input.Revision,token);
        var summary = await staging.FindAsync(Actor,id,token);
        if (summary is not null)
        {
            await signals.NotifyActivityAsync(new(Actor, "import_submitted",
                $"Spatial import ready for review: {summary.Filename}",
                $"ملف استيراد بيانات مكانية جاهز للمراجعة: {summary.Filename}",
                $"/workspace/imports?job={id}", summary.AuthorityLayerId, summary.ScopeId, null, null, nameof(AccessAction.Review)));
        }
        return Ok(summary);
    });

    [HttpPost("{id:guid}/retry")]
    public Task<IActionResult> Retry(Guid id,RetryShapefile input,CancellationToken token) => ExecuteAsync(async () =>
    {
        var replacement = await staging.RetryAsync(Actor,id,input.ClientJobId,token);
        return CreatedAtAction(nameof(Read),new { id=replacement },await staging.FindAsync(Actor,replacement,token));
    });

    private async Task<IActionResult> ExecuteAsync(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (ReviewWorkflowException error)
        {
            return error.Failure switch
            {
                ReviewFailure.NotFound => NotFound(),
                ReviewFailure.Forbidden => Problem(statusCode:403,title:error.Message),
                ReviewFailure.Conflict => Problem(statusCode:409,title:error.Message),
                _ => Problem(statusCode:400,title:error.Message),
            };
        }
        catch (HttpRequestException) { return Problem(statusCode:503,title:"Shapefile reader is unavailable."); }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            return Problem(statusCode:504,title:"Shapefile decoding timed out. The upload is still saved.");
        }
    }

    private sealed record ReaderProblem(string Message);
}
