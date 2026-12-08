using ACUD.Application;
using ACUD.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace ACUD.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/v1")]
public sealed class SystemController(ACUDDbContext database) : ControllerBase
{
    [HttpGet("health")]
    [ProducesResponseType<HealthStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType<HealthStatus>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<HealthStatus>> Health(CancellationToken cancellationToken)
    {
        try
        {
            await database.PostgisVersionAsync(cancellationToken);
            return Ok(new HealthStatus("ready"));
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new HealthStatus("unavailable"));
        }
    }

    [HttpGet("system/reference-geometry")]
    [ProducesResponseType<ReferenceGeometry>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ReferenceGeometry>> GetReference(CancellationToken cancellationToken) =>
        Ok(await database.ReadReferenceAsync(cancellationToken));
}
