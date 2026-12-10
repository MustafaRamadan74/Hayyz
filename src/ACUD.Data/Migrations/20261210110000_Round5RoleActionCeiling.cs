using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261210110000_Round5RoleActionCeiling")]
public sealed class Round5RoleActionCeiling : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(Round5RoleActionCeiling).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round5-ceiling.sql")
            ?? throw new InvalidOperationException("Missing Round 5 role action ceiling migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Round 5 role action ceiling uses forward migrations.");
}
