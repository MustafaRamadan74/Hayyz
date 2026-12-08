using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261207120000_OperationalDecisions")]
public sealed class OperationalDecisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(OperationalDecisions).Assembly
            .GetManifestResourceStream("ACUD.Data.Schema.operational-decisions.sql")
            ?? throw new InvalidOperationException("Missing operational decision migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Operational decisions are retained through forward migrations.");
}
