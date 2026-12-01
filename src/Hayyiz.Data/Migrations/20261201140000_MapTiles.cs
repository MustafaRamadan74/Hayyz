using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261201140000_MapTiles")]
public sealed class MapTiles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;
        CREATE INDEX cp_parcel_text_search ON gis.cp_parcel USING gin ((
            catalog.search_key(parcel_number) || '|' || catalog.search_key(district_name) || '|' || catalog.search_key(project_name)
        ) public.gin_trgm_ops);
        CREATE INDEX au_cluster_text_search ON gis.au_cluster USING gin ((
            catalog.search_key(name) || '|' || '' || '|' || ''
        ) public.gin_trgm_ops);
        CREATE INDEX au_setback_text_search ON gis.au_setback_area USING gin ((
            catalog.search_key(parcel_number) || '|' || '' || '|' || ''
        ) public.gin_trgm_ops);
        CREATE INDEX au_gross_text_search ON gis.au_gross_land_area USING gin ((
            catalog.search_key(parcel_number) || '|' || '' || '|' || ''
        ) public.gin_trgm_ops);
        CREATE INDEX au_district_text_search ON gis.au_district_project USING gin ((
            catalog.search_key(name) || '|' || '' || '|' || catalog.search_key(project_name)
        ) public.gin_trgm_ops);

        CREATE TABLE catalog.map_revision (
            singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
            revision bigint NOT NULL DEFAULT 0
        );
        INSERT INTO catalog.map_revision DEFAULT VALUES;

        CREATE FUNCTION catalog.advance_map_revision() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
        BEGIN
            UPDATE catalog.map_revision SET revision=revision+1 WHERE singleton;
            RETURN NULL;
        END $$;
        REVOKE ALL ON FUNCTION catalog.advance_map_revision() FROM PUBLIC;

        CREATE TRIGGER map_geometry_revision
            AFTER INSERT OR UPDATE OF version, archived OR DELETE ON gis.feature_registry
            FOR EACH STATEMENT EXECUTE FUNCTION catalog.advance_map_revision();
        CREATE TRIGGER map_scope_revision
            AFTER INSERT OR UPDATE OR DELETE ON auth.feature_scopes
            FOR EACH STATEMENT EXECUTE FUNCTION catalog.advance_map_revision();

        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
                GRANT SELECT ON catalog.map_revision TO hayyiz_api;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Map revisions use forward migrations.");
}
