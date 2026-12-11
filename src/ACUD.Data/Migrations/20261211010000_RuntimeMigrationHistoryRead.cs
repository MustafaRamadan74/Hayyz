using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261211010000_RuntimeMigrationHistoryRead")]
public sealed class RuntimeMigrationHistoryRead : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
                GRANT SELECT ON TABLE public."__EFMigrationsHistory" TO hayyiz_api;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
                REVOKE SELECT ON TABLE public."__EFMigrationsHistory" FROM hayyiz_api;
            END IF;
        END $$;
        """);
}
