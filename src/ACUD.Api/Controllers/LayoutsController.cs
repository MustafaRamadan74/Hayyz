using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record LayoutInput(Guid FeatureId, Guid ScopeId, [Required, StringLength(200)] string Title,
    double[]? Extent, [Range(1, int.MaxValue)] int? ExpectedVersion);
public sealed record LayoutAction([Range(1,int.MaxValue)] int Version, [Required] bool? Confirm);
public sealed record LayoutChoice(Guid LayoutId, string Title, int Version);
public sealed record LayoutVersion(Guid LayoutId, Guid FeatureId, Guid ScopeId, Guid OwnerId, int Version,
    int? PublishedVersion, long FeatureVersion, string Title, string Template, double[] Extent, string Legend,
    bool NorthArrow, JsonElement Geometry, DateTime CreatedAt);

[ApiController]
[Route("api/v1/layouts")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LayoutsController(ACUDDbContext database, IHttpClientFactory clients) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public Task<List<LayoutChoice>> List(CancellationToken token) =>
        database.Database.SqlQuery<LayoutChoice>($"""
            SELECT l.layout_id AS "LayoutId",v.title AS "Title",v.version_no AS "Version"
            FROM operations.layouts l JOIN gis.feature_registry f ON f.feature_id=l.feature_id
            JOIN operations.layout_versions v ON v.layout_id=l.layout_id AND v.version_no=CASE
                WHEN (l.owner_id={Actor} AND review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'ManageLayout'))
                     OR review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'PublishLayout')
                THEN l.latest_version ELSE l.published_version END
            WHERE NOT f.archived AND review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'View')
            ORDER BY v.created_at DESC,l.layout_id LIMIT 40
            """).ToListAsync(token);

    [HttpGet("{id:guid}", Name = nameof(Layout))]
    public async Task<ActionResult<LayoutVersion>> Layout(Guid id, [FromQuery, Range(1,int.MaxValue)] int? version,
        CancellationToken token) => await ReadAsync(id, version, token) is { } layout ? layout : NotFound();

    [HttpPost]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<LayoutVersion>> Save([FromRoute] Guid? id, LayoutInput input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Title) || !ValidExtent(input.Extent)
            || (id is not null && input.ExpectedVersion is null)) return BadRequest();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var feature = await database.Database.SqlQuery<LayoutFeature>($"""
            SELECT f.layer_id AS "LayerId",f.version AS "Version",
                ARRAY[ST_XMin(ST_Expand(p.shape,10)),ST_YMin(ST_Expand(p.shape,10)),
                      ST_XMax(ST_Expand(p.shape,10)),ST_YMax(ST_Expand(p.shape,10))] AS "Extent",
                encode(ST_AsEWKB(p.shape),'hex') AS "Shape"
            FROM gis.feature_registry f JOIN catalog.feature_read p USING (feature_id)
            WHERE f.feature_id={input.FeatureId} AND NOT f.archived AND p.shape IS NOT NULL
                AND ST_SRID(p.shape)=22992
                AND review.can_use({Actor},{input.ScopeId},f.layer_id,f.feature_id,'View')
            """).SingleOrDefaultAsync(token);
        if (feature is null) return NotFound();
        if (!await PermittedAsync(input.FeatureId, input.ScopeId, "ManageLayout", token)) return Forbid();

        var key = id ?? Guid.NewGuid();
        var version = 1;
        if (id.HasValue)
        {
            var current = await database.Database.SqlQuery<LayoutHead>($"""
                SELECT owner_id AS "OwnerId",feature_id AS "FeatureId",scope_id AS "ScopeId",latest_version AS "Version"
                FROM operations.layouts WHERE layout_id={key} FOR UPDATE
                """).SingleOrDefaultAsync(token);
            if (current is null || current.OwnerId != Actor || current.FeatureId != input.FeatureId || current.ScopeId != input.ScopeId)
                return NotFound();
            if (current.Version != input.ExpectedVersion)
                return Problem(statusCode:409,title:"The layout changed. Reload before saving.");
            version = current.Version+1;
        }
        else await database.Database.ExecuteSqlAsync($"""
            INSERT INTO operations.layouts (layout_id,feature_id,scope_id,owner_id)
                VALUES ({key},{input.FeatureId},{input.ScopeId},{Actor})
            """,token);

        var extent = input.Extent ?? feature.Extent;
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO operations.layout_versions (layout_id,version_no,feature_version,title,template,shape,
                extent,legend,created_by)
            VALUES ({key},{version},{feature.Version},{input.Title.Trim()},'parcel-a4',ST_GeomFromEWKB(decode({feature.Shape},'hex')),
                {extent},{feature.LayerId},{Actor});
            UPDATE operations.layouts SET latest_version={version} WHERE layout_id={key};
            """,token);
        await transaction.CommitAsync(token);
        var result = await ReadAsync(key,version,token);
        return id is null ? CreatedAtRoute(nameof(Layout),new { id=key,version },result) : Ok(result);
    }

    [HttpPost("{id:guid}/publish")]
    public async Task<IActionResult> Publish(Guid id, LayoutAction input, CancellationToken token)
    {
        if (input.Confirm != true) return BadRequest();
        var version = await ReadAsync(id,input.Version,token);
        if (version is null) return NotFound();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        if (await database.Database.ExecuteSqlAsync($"""
            UPDATE operations.layouts l SET published_version={input.Version}
            WHERE l.layout_id={id} AND l.latest_version={input.Version} AND EXISTS (
                SELECT FROM gis.feature_registry f WHERE f.feature_id=l.feature_id AND NOT f.archived
                    AND review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'View')
                    AND review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'PublishLayout')
            )
            """,token) != 1) return Problem(statusCode:409,title:"The draft or publication grant changed.");
        await RecordAsync(id,input.Version,"Publish",token);
        await transaction.CommitAsync(token);
        return NoContent();
    }

    [HttpPost("{id:guid}/export")]
    public async Task<IActionResult> Export(Guid id, LayoutAction input, CancellationToken token)
    {
        if (input.Confirm != true) return BadRequest();
        var layout = await ReadAsync(id,input.Version,token);
        if (layout is null) return NotFound();
        if (!await PermittedAsync(layout.FeatureId,layout.ScopeId,"Export",token)) return Forbid();
        using var printer = clients.CreateClient("parcel-pdf");
        if (printer.BaseAddress is null) return StatusCode(503);
        try
        {
            using var content = new StringContent(Render(layout),Encoding.UTF8,"text/html");
            using var response = await printer.PostAsync("/render",content,token);
            if (response.StatusCode != HttpStatusCode.OK) return StatusCode(503);
            var pdf = await response.Content.ReadAsByteArrayAsync(token);
            await RecordAsync(id,input.Version,"Export",token);
            return File(pdf,"application/pdf",$"ACUD-layout-v{input.Version}.pdf");
        }
        catch (HttpRequestException) { return StatusCode(503); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return StatusCode(504); }
    }

    private Task<LayoutVersion?> ReadAsync(Guid id, int? version, CancellationToken token) =>
        database.Database.SqlQuery<LayoutVersion>($"""
            SELECT l.layout_id AS "LayoutId",l.feature_id AS "FeatureId",l.scope_id AS "ScopeId",l.owner_id AS "OwnerId",
                v.version_no AS "Version",l.published_version AS "PublishedVersion",v.feature_version AS "FeatureVersion",
                v.title AS "Title",v.template AS "Template",v.extent AS "Extent",v.legend AS "Legend",
                v.north_arrow AS "NorthArrow",ST_AsGeoJSON(v.shape,17)::jsonb AS "Geometry",v.created_at AS "CreatedAt"
            FROM operations.layouts l JOIN operations.layout_versions v USING (layout_id)
            JOIN gis.feature_registry f ON f.feature_id=l.feature_id
            WHERE l.layout_id={id} AND NOT f.archived AND review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'View')
              AND v.version_no=COALESCE({version},
                  CASE WHEN (l.owner_id={Actor} AND review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'ManageLayout'))
                         OR review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'PublishLayout')
                       THEN l.latest_version ELSE l.published_version END)
              AND (review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'PublishLayout')
                   OR v.version_no=l.published_version
                   OR (l.owner_id={Actor} AND review.can_use({Actor},l.scope_id,f.layer_id,f.feature_id,'ManageLayout')))
            """).SingleOrDefaultAsync(token);

    private Task<bool> PermittedAsync(Guid feature, Guid scope, string permission, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM gis.feature_registry f WHERE f.feature_id={feature} AND NOT f.archived
                AND review.can_use({Actor},{scope},f.layer_id,f.feature_id,{permission})) AS "Value"
            """).SingleAsync(token);

    private Task<int> RecordAsync(Guid id, int version, string action, CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            INSERT INTO operations.layout_events (layout_id,version_no,actor_id,actor_name,action)
            SELECT {id},{version},u."Id",u."UserName",{action} FROM auth.users u WHERE u."Id"={Actor} AND u."IsActive"
            """,token);

    private static bool ValidExtent(double[]? values) =>
        values is null || values.Length==4 && values.All(double.IsFinite)
        && values.All(value=>Math.Abs(value)<10_000_000)
        && values[2]-values[0] is >1 and <200_000 && values[3]-values[1] is >1 and <200_000;

    private static string Render(LayoutVersion layout)
    {
        const int width = 680;
        const int height = 560;
        var extent = layout.Extent;
        var factor = Math.Min(width/(extent[2]-extent[0]),height/(extent[3]-extent[1]));
        var xOffset = (width-(extent[2]-extent[0])*factor)/2;
        var yOffset = (height-(extent[3]-extent[1])*factor)/2;
        var path = new StringBuilder();
        foreach (var polygon in layout.Geometry.GetProperty("coordinates").EnumerateArray())
            foreach (var ring in polygon.EnumerateArray())
            {
                var operation = 'M';
                foreach (var point in ring.EnumerateArray())
                {
                    path.Append(operation).Append(CultureInvariant(xOffset+(point[0].GetDouble()-extent[0])*factor))
                        .Append(' ').Append(CultureInvariant(yOffset+(extent[3]-point[1].GetDouble())*factor));
                    operation = 'L';
                }
                path.Append('Z');
            }
        var scale = CultureInvariant(width/factor);
        return $$"""
            <!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy"
              content="default-src 'none'; style-src 'unsafe-inline'">
            <style>@page{size:A4;margin:15mm}body{color:#12332a;font:13pt 'Noto Sans','Noto Sans Arabic',sans-serif}
            svg{width:100%;border:1px solid #bacfc6}h1{overflow-wrap:anywhere}</style></head>
            <body><header>ACUD<h1 dir="auto">{{HtmlEncoder.Default.Encode(layout.Title)}}</h1></header>
            <svg viewBox="0 0 680 560"><path d="{{path}}" fill="#c9e3d9" fill-rule="evenodd" stroke="#245a49" stroke-width="2"/>
            <text x="620" y="45" font-size="25">↑ N</text></svg>
            <p>EPSG:22992 · {{HtmlEncoder.Default.Encode(layout.Legend)}} · {{scale}} m across map · v{{layout.Version}}</p></body></html>
            """;
    }

    private static string CultureInvariant(double value) => value.ToString("0.###",CultureInfo.InvariantCulture);
    private sealed record LayoutFeature(string LayerId,long Version,double[] Extent,string Shape);
    private sealed record LayoutHead(Guid OwnerId,Guid FeatureId,Guid ScopeId,int Version);
}
