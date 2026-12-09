using System.Text.Json;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Api.Controllers;

/// <summary>Summary metrics and scoped parcel map features for the executive dashboard.</summary>
public sealed record DashboardSummary(
    int TotalParcels,
    double TotalAreaSqM,
    double TotalAreaFeddan,
    int PendingReviewCount,
    int PendingRemovalCount,
    int LicensedCount,
    double LicensedPercent,
    DashboardCategory[] Categories,
    DashboardDistrict[] ByDistrict,
    DashboardLandUse[] ByLandUse,
    DashboardLicenseStatus[] ByLicenseStatus,
    DashboardDeveloper[] TopDevelopers,
    string[] AllDistricts,
    DashboardLandUseOption[] AllLandUses,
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

/// <summary>Aggregated count by licensing status.</summary>
public sealed record DashboardLicenseStatus(int Status, string LabelEn, string LabelAr, int Count);

/// <summary>Aggregated count and area for top developers.</summary>
public sealed record DashboardDeveloper(string Developer, int Count, double AreaSqM);

/// <summary>Filter option for land use codes.</summary>
public sealed record DashboardLandUseOption(int Code, string Label);

/// <summary>Parcel summary and geometry rendered on the executive dashboard map.</summary>
public sealed record DashboardParcel(
    Guid FeatureId,
    string LayerId,
    string Label,
    string? District,
    string? Project,
    string? Developer,
    int? StatusId,
    int LicenseStatus,
    string Category,
    double AreaSqM,
    string? UseLabel,
    JsonElement? Geometry);

[ApiController]
[Route("api/v1/dashboard")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DashboardController(ACUDDbContext database, ILogger<DashboardController> logger) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("summary")]
    [ProducesResponseType<DashboardSummary>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DashboardSummary>> Summary(
        [FromQuery] string? category = null,
        [FromQuery] Guid? scopeId = null,
        [FromQuery] string? district = null,
        [FromQuery] int? landUse = null,
        CancellationToken token = default)
    {
        var filterCategory = category is "transacted" or "untransacted" or "utility" ? category : null;
        var filterDistrict = string.IsNullOrWhiteSpace(district) ? null : district.Trim();
        try
        {
            var json = await database.Database.SqlQuery<string>($"""
                SELECT gis.dashboard_summary({Actor}, {filterCategory}, {scopeId}, {filterDistrict}, {landUse}) AS "Value"
                """).SingleAsync(token);

            return JsonSerializer.Deserialize<DashboardSummary>(json)!;
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            logger.LogError(ex, "Dashboard query failed because required database migrations have not been applied.");
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Dashboard database schema is pending migration.");
        }
    }
}
