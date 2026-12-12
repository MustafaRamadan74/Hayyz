using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261212100000_Round8DocumentIndex")]
public sealed class Round8DocumentIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var resource = typeof(Round8DocumentIndex).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round8-document-index.sql")
            ?? throw new InvalidOperationException("Missing Round 8 document-index migration script.");
        using var reader = new StreamReader(resource);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Round 8 document index uses forward migrations.");
}
