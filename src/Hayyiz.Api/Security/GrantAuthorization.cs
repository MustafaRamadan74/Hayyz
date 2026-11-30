using System.Security.Claims;
using Hayyiz.Data;
using Microsoft.AspNetCore.Authorization;

namespace Hayyiz.Api.Security;

public sealed record FeatureResource(Guid FeatureId);
public sealed record LayerScopeResource(string LayerId, Guid ScopeId);
public sealed record AccountAdministrationResource;
public sealed record GrantRequirement(AccessAction Action) : IAuthorizationRequirement;

public sealed class GrantAuthorization(AccessCatalog catalog, IHttpContextAccessor http)
    : AuthorizationHandler<GrantRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, GrantRequirement requirement)
    {
        if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor))
            return;
        var token = http.HttpContext?.RequestAborted ?? CancellationToken.None;
        var allowed = context.Resource switch
        {
            FeatureResource feature => await catalog.AllowsFeatureAsync(actor, feature.FeatureId, requirement.Action, token),
            LayerScopeResource layer => await catalog.AllowsLayerScopeAsync(actor, layer.LayerId, layer.ScopeId, requirement.Action, token),
            AccountAdministrationResource when requirement.Action == AccessAction.ManageUsers =>
                await catalog.AllowsAccountAdministrationAsync(actor, token),
            _ => false
        };
        if (allowed) context.Succeed(requirement);
    }
}
