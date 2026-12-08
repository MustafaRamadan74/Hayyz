using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261207140000_GovernedRemoval")]
public sealed class GovernedRemoval : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(GovernedRemoval).Assembly.GetManifestResourceStream("ACUD.Data.Schema.governed-removal.sql")
            ?? throw new InvalidOperationException("Missing removal governance migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Removal decisions and archive records are retained through forward migrations.");
}
