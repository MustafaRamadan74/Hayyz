using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hayyiz.Api.Controllers;

[ApiController]
[Route("api/v1/access")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AccessController(IAuthorizationService authorization) : ControllerBase
{
    [HttpGet("features/{featureId:guid}/{permissionName}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CheckFeature(Guid featureId, string permissionName)
    {
        if (!TryAction(permissionName, out var permission)) return BadRequest();
        var resource = new FeatureResource(featureId);
        if (!(await authorization.AuthorizeAsync(User, resource, nameof(AccessAction.View))).Succeeded) return NotFound();
        return (await authorization.AuthorizeAsync(User, resource, permission.ToString())).Succeeded ? NoContent() : Forbid();
    }

    [HttpGet("layers/{layerId}/scopes/{scopeId:guid}/{permissionName}")]
    public async Task<IActionResult> CheckLayerScope(string layerId, Guid scopeId, string permissionName)
    {
        if (!TryAction(permissionName, out var permission)) return BadRequest();
        var resource = new LayerScopeResource(layerId, scopeId);
        if (!(await authorization.AuthorizeAsync(User, resource, nameof(AccessAction.View))).Succeeded) return NotFound();
        return (await authorization.AuthorizeAsync(User, resource, permission.ToString())).Succeeded ? NoContent() : Forbid();
    }

    internal static bool TryAction(string value, out AccessAction action) =>
        Enum.TryParse(value, ignoreCase: true, out action)
        && string.Equals(action.ToString(), value, StringComparison.OrdinalIgnoreCase);
}
