using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130100500_ReviewFoundation")]
public sealed class ReviewFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(ReviewFoundation).Assembly
            .GetManifestResourceStream("Hayyiz.Data.Schema.review-v1.sql")
            ?? throw new InvalidOperationException("Missing review migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER audit_sheet_links ON records.feature_sheet_rows;
        DROP TRIGGER audit_feature_version ON gis.feature_registry;
        DROP TRIGGER audit_user_roles ON auth.user_roles;
        ALTER TABLE records.feature_sheet_rows DROP COLUMN confirmed_by_user_id;
        DROP SCHEMA review CASCADE;
        DROP TABLE auth.feature_scopes, auth.access_grants, auth.actions, auth.scopes;
        DROP SCHEMA audit CASCADE;
        DELETE FROM auth.roles WHERE "Id" IN (
            '6ceaa385-c6aa-4ed4-90b9-7c906d261001', '6ceaa385-c6aa-4ed4-90b9-7c906d261002',
            '6ceaa385-c6aa-4ed4-90b9-7c906d261003', '6ceaa385-c6aa-4ed4-90b9-7c906d261004');
        """);
}
