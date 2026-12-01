
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261201120000_ShapefileImport")]
public sealed class ShapefileImport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(ShapefileImport).Assembly.GetManifestResourceStream("Hayyiz.Data.Schema.shapefile-import.sql")
            ?? throw new InvalidOperationException("Missing Shapefile import migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Published layers and staged requests are retained through forward migrations.");
}
