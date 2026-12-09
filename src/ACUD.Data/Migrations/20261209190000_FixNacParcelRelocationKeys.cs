using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261209190000_FixNacParcelRelocationKeys")]
public sealed class FixNacParcelRelocationKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(FixNacParcelRelocationKeys).Assembly.GetManifestResourceStream("ACUD.Data.Schema.nac-relocate-fix.sql")
            ?? throw new InvalidOperationException("Missing NAC parcel relocation key fix script.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("NAC parcel relocation key fix uses forward migrations.");
}
