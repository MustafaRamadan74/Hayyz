using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261212090000_Round7Fixes")]
public sealed class Round7Fixes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(Round7Fixes).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round7-fixes.sql")
            ?? throw new InvalidOperationException("Missing Round 7 SQL migration script.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(Round7Footprints.Bind(reader.ReadToEnd()));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Round 7 migration uses forward migrations.");
}
