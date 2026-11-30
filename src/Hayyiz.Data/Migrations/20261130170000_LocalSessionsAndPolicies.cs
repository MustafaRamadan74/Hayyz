using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130170000_LocalSessionsAndPolicies")]
public sealed class LocalSessionsAndPolicies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(LocalSessionsAndPolicies).Assembly.GetManifestResourceStream(
            "Hayyiz.Data.Schema.sessions-v1.sql") ?? throw new InvalidOperationException("Missing session migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE OR REPLACE FUNCTION docs.feature_has_grant(feature uuid, actor uuid, action_name text) RETURNS boolean
        LANGUAGE sql STABLE AS $$
            SELECT EXISTS (
                SELECT 1 FROM gis.feature_registry f JOIN auth.feature_scopes s USING (feature_id)
                JOIN auth.access_grants g ON g.scope_id=s.scope_id AND g.layer_id=f.layer_id
                JOIN auth.users u ON u."Id"=g.user_id AND u."IsActive"
                WHERE f.feature_id=feature AND g.user_id=actor AND g.action=action_name
            );
        $$;
        DROP TRIGGER audit_account_state ON auth.users;
        DROP FUNCTION audit.account_state();
        DROP VIEW auth.effective_grants;
        DROP TABLE auth.sessions;
        """);
}
