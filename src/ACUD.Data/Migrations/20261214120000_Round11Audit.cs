using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261214120000_Round11Audit")]
public sealed class Round11Audit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(Round11Audit).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round11-audit.sql")
            ?? throw new InvalidOperationException("Missing Round 11 audit migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Audit function changes require a forward migration.");
}
