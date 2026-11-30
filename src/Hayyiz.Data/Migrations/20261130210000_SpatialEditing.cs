using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130210000_SpatialEditing")]
public sealed class SpatialEditing : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(SpatialEditing).Assembly.GetManifestResourceStream("Hayyiz.Data.Schema.spatial-editing.sql")
            ?? throw new InvalidOperationException("Missing spatial editing migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Spatial review decisions and lineage are retained through forward migrations.");
}
