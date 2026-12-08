using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261208110000_DocumentRemoval")]
public sealed class DocumentRemoval : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(DocumentRemoval).Assembly.GetManifestResourceStream("ACUD.Data.Schema.document-removal.sql")
            ?? throw new InvalidOperationException("Missing document removal migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Document removal history uses forward migrations.");
}
