using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261210100000_Round5RoleGrantsAndPolish")]
public sealed class Round5RoleGrantsAndPolish : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(Round5RoleGrantsAndPolish).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round5-fixes.sql")
            ?? throw new InvalidOperationException("Missing Round 5 role grants migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Round 5 role grants use forward migrations.");
}
