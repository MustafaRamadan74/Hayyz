using Microsoft.EntityFrameworkCore;

namespace Hayyiz.Data;

public enum AccessAction { View, Export, UploadDocument, ProposeEdit, Review, PublishLayer, ManageUsers }

public sealed record AccessGrant(string LayerId, Guid ScopeId, string ScopeCode, string Action);

public sealed class AccessCatalog(HayyizDbContext db)
{
    public Task<bool> AllowsFeatureAsync(Guid actor, Guid feature, AccessAction action, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT docs.feature_has_grant({feature},{actor},{action.ToString()}) AS "Value"
            """).SingleAsync(token);

    public Task<bool> AllowsLayerScopeAsync(Guid actor, string layer, Guid scope, AccessAction action, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM auth.effective_grants
            WHERE user_id={actor} AND layer_id={layer} AND scope_id={scope} AND action={action.ToString()}) AS "Value"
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
