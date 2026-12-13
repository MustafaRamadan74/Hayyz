using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261213131000_RefreshDocumentTextIndex")]
public sealed class RefreshDocumentTextIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        GRANT UPDATE (page_label,extracted_text), DELETE ON docs.document_text_index TO hayyiz_api;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        REVOKE UPDATE (page_label,extracted_text), DELETE ON docs.document_text_index FROM hayyiz_api;
        """);
}
