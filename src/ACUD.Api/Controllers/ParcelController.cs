using System.ComponentModel.DataAnnotations;
using System.Globalization;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;

namespace ACUD.Api.Controllers;

public sealed record MapFeatures(int Srid, IReadOnlyList<MapFeature> Items);
public sealed record LayerDictionary(IReadOnlyList<LayerField> Fields, IReadOnlyList<DomainValue> Domains);
public sealed record LayerExtent(int Srid, double[]? Bounds);

[ApiController]
[Route("api/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ParcelController(ParcelReads parcels) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("layers")]
    public async Task<ActionResult<List<LayerSummary>>> Layers(CancellationToken token) =>
        await parcels.LayersAsync(Actor, token);

    [HttpGet("layers/{layerId}/dictionary")]
    public async Task<ActionResult<LayerDictionary>> Dictionary(string layerId, CancellationToken token)
    {
        var fields = await parcels.FieldsAsync(Actor, layerId, token);
        return fields.Count == 0 ? NotFound() : new LayerDictionary(fields, await parcels.DomainsAsync(Actor, layerId, token));
    }

    [HttpGet("layers/{layerId}/extent")]
    public async Task<ActionResult<LayerExtent>> Extent(string layerId, [FromQuery] Guid? scope, CancellationToken token)
    {
        var layer = (await parcels.LayersAsync(Actor, token)).FirstOrDefault(item => item.LayerId == layerId);
        return layer is null ? NotFound() : new LayerExtent(layer.Srid, await parcels.ExtentAsync(Actor, layerId, token, scope));
    }

    [HttpGet("layers/{layerId}/features")]
    public async Task<ActionResult<MapFeatures>> Map(string layerId, [FromQuery, StringLength(120)] string bbox,
        [FromQuery, Range(1, 500)] int limit = 200, [FromQuery] Guid? scope = null, CancellationToken token = default)
    {
        var values = new double[4];
        var segments = bbox.Split(',');
        if (segments.Length != 4 || segments.Where((part, index) =>
                !double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out values[index])
                || !double.IsFinite(values[index])).Any() || values[0] >= values[2] || values[1] >= values[3])
            return BadRequest(new { message = "Supply minX,minY,maxX,maxY in EPSG:22992." });
        if (!(await parcels.LayersAsync(Actor, token)).Any(layer => layer.LayerId == layerId)) return NotFound();
        return new MapFeatures(22992, await parcels.InBoundsAsync(Actor, layerId,
            new MapBounds(values[0], values[1], values[2], values[3]), limit, token, scope));
    }

    [HttpGet("features")]
    public async Task<ActionResult<FeaturePage>> List([FromQuery, StringLength(100)] string? q = null,
        [FromQuery] Guid? scopeId = null, [FromQuery, StringLength(120)] string? district = null,
        [FromQuery, Range(1, 10000)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 20,
        CancellationToken token = default) =>
        await parcels.ListAsync(Actor, q, scopeId, district, page, pageSize, token);

    [HttpGet("features/search")]
    public async Task<ActionResult<FeaturePage>> Search([FromQuery, Required, StringLength(100)] string q,
        [FromQuery, Range(1, 10000)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 25,
        CancellationToken token = default) =>
        await parcels.SearchAsync(Actor, q, page, pageSize, token);

    [HttpGet("features/{featureId:guid}")]
    [ProducesResponseType<FeatureCard>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FeatureCard>> Read(Guid featureId, CancellationToken token)
    {
        var card = await parcels.CardAsync(Actor, featureId, export: false, token);
        return card is null ? NotFound() : card;
    }

    [HttpGet("features/{featureId:guid}/sheets")]
    public async Task<ActionResult<List<LinkedSheetRow>>> Sheets(Guid featureId,
        [FromQuery, Range(1, 10000)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 25,
        CancellationToken token = default)
    {
        if (!await parcels.VisibleAsync(Actor, featureId, token))
            return NotFound();
        return await parcels.LinkedSheetsAsync(Actor, featureId, page, pageSize, token);
    }

    [HttpGet("features/{featureId:guid}/history")]
    public async Task<ActionResult<List<ApprovedFeatureVersion>>> History(Guid featureId,
        [FromQuery, Range(1, 10000)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 25,
        CancellationToken token = default)
    {
        if (!await parcels.VisibleAsync(Actor, featureId, token)) return NotFound();
        return await parcels.HistoryAsync(Actor, featureId, page, pageSize, token);
    }
}
