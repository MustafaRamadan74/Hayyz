using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Mvc;

namespace Hayyiz.Api.Controllers;

[ApiController]
[Route("api/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MapTilesController(MapTiles tiles) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("map-revision")]
    public async Task<IActionResult> Revision(CancellationToken token) =>
        Ok(new { revision = await tiles.RevisionAsync(Actor, token) });

    [HttpGet("layers/{layerId}/tiles/{z:int}/{x:int}/{y:int}.pbf")]
    public async Task<IActionResult> Read(string layerId, int z, int x, int y, [FromQuery] Guid? scope,
        CancellationToken token)
    {
        if (layerId.Length > 80 || !MapTiles.Valid(z, x, y)) return NotFound();
        var tile = await tiles.ReadAsync(Actor, layerId, scope, z, x, y, token);
        if (tile is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["Server-Timing"] = tile.CacheHit ? "tile-cache;desc=hit" : "tile-cache;desc=miss";
        return File(tile.Bytes, "application/vnd.mapbox-vector-tile");
    }
}
