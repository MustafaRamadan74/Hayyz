using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hayyiz.Data;

public sealed record AdminAccount(Guid Id, string UserName, bool Active, string[] Roles);

public sealed class AccountChanges(HayyizDbContext db)
{
    public Task<List<AdminAccount>> ListAccountsAsync(int page, CancellationToken token) =>
        db.Database.SqlQuery<AdminAccount>($"""
            SELECT account."Id", account."UserName", account."IsActive" AS "Active",
                   ARRAY(SELECT role."Name" FROM auth.user_roles member JOIN auth.roles role ON role."Id"=member."RoleId"
                         WHERE member."UserId"=account."Id" ORDER BY role."Name")::text[] AS "Roles"
            FROM auth.users account
            WHERE account."UserName" IS NOT NULL
            ORDER BY account."NormalizedUserName", account."Id"
            LIMIT 50 OFFSET {(page-1)*50}
            """).ToListAsync(token);

    public async Task<IDbContextTransaction> BeginAsync(Guid actor, CancellationToken token, bool serializeAdministration = false)
    {
        var tx = await db.Database.BeginTransactionAsync(token);
        try
        {
            if (serializeAdministration)
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992, 701)", token);
            await db.Database.ExecuteSqlAsync($"SELECT set_config('hayyiz.actor_id',{actor.ToString()},true)", token);
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    public Task<List<AccessGrant>> ListGrantsAsync(Guid actor, Guid subject, CancellationToken token) =>
        db.Database.SqlQuery<AccessGrant>($"""
            SELECT g.layer_id AS "LayerId",g.scope_id AS "ScopeId",s.code AS "ScopeCode",g.action AS "Action"
            FROM auth.access_grants g JOIN auth.scopes s USING (scope_id)
            WHERE g.user_id={subject} AND EXISTS (SELECT FROM auth.effective_grants mine
                WHERE mine.user_id={actor} AND mine.layer_id=g.layer_id AND mine.scope_id=g.scope_id AND mine.action='ManageUsers')
            ORDER BY g.layer_id,s.code,g.action
            """).ToListAsync(token);

    public Task AddGrantAsync(Guid actor, Guid subject, string layer, Guid scope, AccessAction action, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO auth.access_grants (user_id,layer_id,scope_id,action,granted_by)
            VALUES ({subject},{layer},{scope},{action.ToString()},{actor}) ON CONFLICT DO NOTHING
            """, token);

    public Task RemoveGrantAsync(Guid subject, string layer, Guid scope, AccessAction action, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            DELETE FROM auth.access_grants
            WHERE user_id={subject} AND layer_id={layer} AND scope_id={scope} AND action={action.ToString()}
            """, token);
}
