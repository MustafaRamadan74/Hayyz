using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261207110000_OfficialIntake")]
public sealed class OfficialIntake : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(OfficialIntake).Assembly
            .GetManifestResourceStream("ACUD.Data.Schema.official-intake.sql")
            ?? throw new InvalidOperationException("Missing official intake migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Official sources and ticket histories use forward migrations.");
}
