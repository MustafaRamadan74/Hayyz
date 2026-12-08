using System.Text.Json;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

/// <summary>Summary metrics and scoped parcel map features for the executive dashboard.</summary>
public sealed record DashboardSummary(
    int TotalParcels,
    double TotalAreaSqM,
    DashboardCategory[] Categories,
    DashboardDistrict[] ByDistrict,
    DashboardLandUse[] ByLandUse,
    DashboardParcel[] Parcels);

/// <summary>Aggregated count, area, and percentage for one land category.</summary>
public sealed record DashboardCategory(string Key, int Count, double AreaSqM, double Percent);

/// <summary>Per-district land category breakdown.</summary>
public sealed record DashboardDistrict(
    string District,
    int Transacted,
    int Untransacted,
    int Utility,
    int Total,
    double AreaSqM);

/// <summary>Aggregated count and area by primary land use.</summary>
public sealed record DashboardLandUse(int Code, string Label, int Count, double AreaSqM);

/// <summary>Parcel summary and geometry rendered on the executive dashboard map.</summary>
public sealed record DashboardParcel(
    Guid FeatureId,
    string LayerId,
    string Label,
    string? District,
    string? Project,
    string Category,
    double AreaSqM,
    string? UseLabel,
    JsonElement? Geometry);

[ApiController]
[Route("api/v1/dashboard")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DashboardController(ACUDDbContext database) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("summary")]
    [ProducesResponseType<DashboardSummary>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DashboardSummary>> Summary(
        [FromQuery] string? category = null,
        [FromQuery] Guid? scopeId = null,
        CancellationToken token = default)
    {
        var filterCategory = category is "transacted" or "untransacted" or "utility" ? category : null;
        var json = await database.Database.SqlQuery<string>($"""
            SELECT gis.dashboard_summary({Actor}, {filterCategory}, {scopeId}) AS "Value"
            """).SingleAsync(token);

        return JsonSerializer.Deserialize<DashboardSummary>(json)!;
    }
}
