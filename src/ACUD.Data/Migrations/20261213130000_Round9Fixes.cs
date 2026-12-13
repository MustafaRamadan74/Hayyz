using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261213130000_Round9Fixes")]
public sealed class Round9Fixes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(Round9Fixes).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round9-fixes.sql")
            ?? throw new InvalidOperationException("Missing Round 9 migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Archive restorations and saved layout selections require forward migrations.");
}
