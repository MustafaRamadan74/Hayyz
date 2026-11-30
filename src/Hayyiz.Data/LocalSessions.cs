using Microsoft.EntityFrameworkCore;

namespace Hayyiz.Data;

public sealed record SessionAccount(Guid UserId, string UserName);

public sealed class LocalSessions(HayyizDbContext db)
{
    public Task AddAsync(byte[] digest, HayyizUser user, DateTime expiresAt, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            DELETE FROM auth.sessions WHERE user_id={user.Id} AND expires_at <= clock_timestamp();
            INSERT INTO auth.sessions (token_digest,user_id,security_stamp,expires_at)
            VALUES ({digest},{user.Id},{user.SecurityStamp!},{expiresAt})
            """, token);

    public Task<SessionAccount?> FindAsync(byte[] digest, CancellationToken token) =>
        db.Database.SqlQuery<SessionAccount>($"""
            SELECT u."Id" AS "UserId", u."UserName" AS "UserName"
            FROM auth.sessions s JOIN auth.users u ON u."Id"=s.user_id
            WHERE s.token_digest={digest} AND s.expires_at > clock_timestamp()
              AND u."IsActive" AND u."SecurityStamp"=s.security_stamp
            """).SingleOrDefaultAsync(token);

    public Task RemoveAsync(byte[] digest, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"DELETE FROM auth.sessions WHERE token_digest={digest}", token);
}
