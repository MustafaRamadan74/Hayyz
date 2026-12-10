using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261210140000_Round6FixesAndOverhaul")]
public sealed class Round6FixesAndOverhaul : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(Round6FixesAndOverhaul).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round6-fixes.sql")
            ?? throw new InvalidOperationException("Missing Round 6 SQL migration script.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Round 6 migration uses forward migrations.");
}
