using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261209100000_PlatformOverhaul")]
public sealed class PlatformOverhaul : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(PlatformOverhaul).Assembly.GetManifestResourceStream("ACUD.Data.Schema.platform-overhaul.sql")
            ?? throw new InvalidOperationException("Missing platform overhaul migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Platform overhaul uses forward migrations.");
}
