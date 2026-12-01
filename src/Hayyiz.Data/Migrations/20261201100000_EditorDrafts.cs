using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261201100000_EditorDrafts")]
public sealed class EditorDrafts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE review.spatial_edits DROP CONSTRAINT spatial_edits_operation_check;
        ALTER TABLE review.spatial_edits ADD CHECK (operation IN
            ('draw','vertices','reshape','replace','move','rotate','split','merge','attributes','multipart','holes','archive'));
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
                GRANT UPDATE (operation,details) ON review.spatial_edits TO hayyiz_api;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Editor draft evidence is retained through forward migrations.");
}
