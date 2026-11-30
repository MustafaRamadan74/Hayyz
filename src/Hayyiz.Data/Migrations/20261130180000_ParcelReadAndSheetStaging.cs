using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130180000_ParcelReadAndSheetStaging")]
public sealed class ParcelReadAndSheetStaging : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(ParcelReadAndSheetStaging).Assembly.GetManifestResourceStream(
            "Hayyiz.Data.Schema.read-catalog-v1.sql") ?? throw new InvalidOperationException("Missing parcel read migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE records.staged_sheet_rows, records.sheet_imports;
        DROP VIEW catalog.feature_read;
        DROP INDEX gis.cp_parcel_read_gist, gis.au_setback_area_read_gist, gis.au_gross_land_area_read_gist,
            gis.au_district_project_read_gist, gis.au_cluster_read_gist;
        DROP FUNCTION catalog.search_key(text);
        """);
}
