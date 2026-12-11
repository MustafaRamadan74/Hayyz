using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261211004000_BuiltInLayoutTemplates")]
public sealed class BuiltInLayoutTemplates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(BuiltInLayoutTemplates).Assembly.GetManifestResourceStream("ACUD.Data.Schema.builtin-layout-templates.sql")
            ?? throw new InvalidOperationException("Missing built-in layout template schema.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Built-in layout templates use forward migrations.");
}
