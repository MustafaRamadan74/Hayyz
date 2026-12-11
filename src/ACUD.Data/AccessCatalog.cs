using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public enum AccessAction
{
    View, Export, UploadDocument, ProposeEdit, Review, PublishLayer, ManageUsers,
    UploadPlanningSource, ReadSource, ClaimTask, DecideRemoval, UseAssistant, ManageLayout, PublishLayout
}

public sealed record AccessGrant(string LayerId, Guid ScopeId, string ScopeCode, string Action);

public sealed class AccessCatalog(ACUDDbContext db)
{
    public Task<bool> AllowsAssistantAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM auth.effective_grants allowed
                JOIN auth.effective_grants visible USING (user_id, layer_id, scope_id)
                WHERE allowed.user_id = {actor} AND allowed.action = 'UseAssistant' AND visible.action = 'View'
            ) AS "Value"
            """).SingleAsync(token);

    public Task<bool> AllowsFeatureAsync(Guid actor, Guid feature, AccessAction action, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT docs.feature_has_grant({feature},{actor},{action.ToString()}) AS "Value"
            """).SingleAsync(token);

    public Task<bool> AllowsLayerScopeAsync(Guid actor, string layer, Guid scope, AccessAction action, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM auth.effective_grants
            WHERE user_id={actor} AND layer_id={layer} AND scope_id={scope} AND action={action.ToString()}) AS "Value"
            """).SingleAsync(token);

    public Task<bool> AllowsScopedFeatureAsync(Guid actor, Guid feature, AccessAction action, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM gis.feature_registry f JOIN auth.feature_scopes s USING (feature_id)
                JOIN auth.effective_grants visible ON visible.layer_id=f.layer_id AND visible.scope_id=s.scope_id
                     AND visible.user_id={actor} AND visible.action='View'
                JOIN auth.effective_grants permitted ON permitted.layer_id=f.layer_id AND permitted.scope_id=s.scope_id
                     AND permitted.user_id={actor} AND permitted.action={action.ToString()}
                WHERE f.feature_id={feature} AND NOT f.archived
            ) AS "Value"
            """).SingleAsync(token);

    public Task<bool> AllowsAccountAdministrationAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM catalog.layers CROSS JOIN auth.scopes)
                AND NOT EXISTS (
                    SELECT 1 FROM catalog.layers l CROSS JOIN auth.scopes s
                    WHERE NOT EXISTS (SELECT 1 FROM auth.effective_grants g WHERE
                        g.user_id={actor} AND g.action='ManageUsers' AND g.layer_id=l.layer_id AND g.scope_id=s.scope_id)
                ) AS "Value"
            """).SingleAsync(token);

    public Task<List<AccessGrant>> ListAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<AccessGrant>($"""
            SELECT g.layer_id AS "LayerId",g.scope_id AS "ScopeId",s.code AS "ScopeCode",g.action AS "Action"
            FROM auth.effective_grants g JOIN auth.scopes s USING (scope_id)
            WHERE g.user_id={actor} ORDER BY g.layer_id,s.code,g.action
            """).ToListAsync(token);
}
