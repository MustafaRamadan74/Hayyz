using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130090000_FeatureCatalog")]
public sealed class FeatureCatalog : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(FeatureCatalog).Assembly
            .GetManifestResourceStream("Hayyiz.Data.Schema.catalog-v1.sql")
            ?? throw new InvalidOperationException("Missing catalog migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
        using var manifest = typeof(FeatureCatalog).Assembly
            .GetManifestResourceStream("Hayyiz.Data.Schema.baseline-v1.json")
            ?? throw new InvalidOperationException("Missing source manifest.");
        using var source = new StreamReader(manifest);
        var hex = Convert.ToHexString(Encoding.UTF8.GetBytes(source.ReadToEnd()));
        migrationBuilder.Sql($"""
            INSERT INTO catalog.layer_fields
                (layer_id, field_name, ordinal, label, field_type, nullable, domain_name, source_metadata)
            SELECT layer.layer_id, field.value->>0, field.ordinality,
                COALESCE(field.value->>6, field.value->>0), field.value->>2,
                (field.value->>3)::boolean, field.value->>5, field.value
            FROM jsonb_array_elements(convert_from(decode('{hex}', 'hex'), 'UTF8')::jsonb->'tables') AS src
            JOIN catalog.layers layer ON layer.table_name = src->>'name'
            CROSS JOIN LATERAL jsonb_array_elements(src->'fields') WITH ORDINALITY AS field;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP SCHEMA records CASCADE;
        DO $$
        DECLARE layer record;
        BEGIN
            FOR layer IN SELECT table_name FROM catalog.layers LOOP
                EXECUTE format('DROP TRIGGER feature_identity ON gis.%I', layer.table_name);
                EXECUTE format('DROP TRIGGER feature_identity_delete ON gis.%I', layer.table_name);
                EXECUTE format('DROP INDEX IF EXISTS gis.%I', layer.table_name || '_legacy_sheet_idx');
                EXECUTE format('ALTER TABLE gis.%I DROP COLUMN feature_id, DROP COLUMN layer_id', layer.table_name);
            END LOOP;
        END $$;
        DROP FUNCTION gis.assign_feature_identity();
        DROP FUNCTION gis.remove_feature_identity();
        DROP TABLE gis.source_feature_keys;
        DROP TABLE gis.feature_registry;
        DROP SCHEMA catalog CASCADE;
        """);
}
