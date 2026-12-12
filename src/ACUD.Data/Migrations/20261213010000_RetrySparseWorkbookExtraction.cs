using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261213010000_RetrySparseWorkbookExtraction")]
public sealed class RetrySparseWorkbookExtraction : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE docs.document_text_jobs j
        SET status='pending',available_at=clock_timestamp(),lease=NULL
        FROM docs.document_versions v
        WHERE v.document_id=j.document_id AND v.version_no=j.version_no
            AND j.status='unreadable' AND lower(v.original_filename) LIKE '%.xlsx';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Workbook extraction retries use forward migrations.");
}
