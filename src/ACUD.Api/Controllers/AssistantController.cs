using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;

namespace ACUD.Api.Controllers;

public sealed record AssistantQuestion([Required, StringLength(100)] string Parcel,
    [Required, StringLength(2000)] string Question, Guid? FeatureId);

[ApiController]
[Route("api/v1/assistant")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AssistantController(ParcelReads parcels, AccessCatalog access, IConfiguration config) : ControllerBase
{
    private static readonly string[] Fields = ["parcel_number","district_name","project_name","landuse_type_id",
        "specific_landuse_id","status_id","allocationd_date","total_area"];

    [HttpPost("ask")]
    public async Task<IActionResult> Ask(AssistantQuestion input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        var grants = await access.ListAsync(actor, token);
        if (!grants.Any(grant => grant.Action == "UseAssistant")) return Forbid();
        var allowedLayers = config.GetSection("ACUD:Assistant:Layers").Get<string[]>() ?? ["cp_parcel"];
        var query = input.Parcel.Trim();
        if (query.Length == 0 || string.IsNullOrWhiteSpace(input.Question)) return BadRequest();

        var matches = (await parcels.SearchAsync(actor, query, 1, 40, token)).Items;
        var visible = new List<FeatureSummary>();
        foreach (var match in matches)
        {
            if (input.FeatureId is Guid selected && match.FeatureId != selected) continue;
            if (allowedLayers.Contains(match.LayerId, StringComparer.Ordinal)
                && await access.AllowsScopedFeatureAsync(actor, match.FeatureId, AccessAction.UseAssistant, token))
                visible.Add(match);
        }
        if (visible.Count == 0) return Ok(new { status = "NoEvidence" });
        if (visible.Count > 1) return Ok(new { status = "ChooseParcel", matches = visible });
        var card = await parcels.CardAsync(actor, visible[0].FeatureId, export: false, token);
        if (card is null) return NotFound();

        var facts = Fields.Where(field => card.Attributes.TryGetProperty(field, out var value) && value.ValueKind != JsonValueKind.Null)
            .ToDictionary(field => field, field => card.Attributes.GetProperty(field).ToString());
        return Ok(new
        {
            status = facts.Count == 0 ? "NoEvidence" : "NeedsConfiguration",
            facts,
            sources = new[] { new { featureId=card.FeatureId, featureVersion=card.Version,
                title=card.Label, path=$"/api/v1/features/{card.FeatureId}" } }
        });
    }
}
