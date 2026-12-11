using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261211003000_AssistantSearchIndexWriterGrants")]
public sealed class AssistantSearchIndexWriterGrants : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_seed') THEN
                GRANT EXECUTE ON FUNCTION catalog.normalize_ar(text) TO hayyiz_seed;
            END IF;
            IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_import_publisher') THEN
                GRANT EXECUTE ON FUNCTION catalog.normalize_ar(text) TO hayyiz_import_publisher;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Assistant search index writer grants use forward migrations.");
}
