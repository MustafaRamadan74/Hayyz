using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261207100000_OperationalFoundation")]
public sealed class OperationalFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(OperationalFoundation).Assembly
            .GetManifestResourceStream("ACUD.Data.Schema.operational-foundation.sql")
            ?? throw new InvalidOperationException("Missing operational foundation migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Operational records are retained through forward migrations.");
}
