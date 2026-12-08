using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261207150000_ParcelLayouts")]
public sealed class ParcelLayouts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.layouts (
            layout_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            feature_id uuid NOT NULL REFERENCES gis.feature_registry,
            scope_id uuid NOT NULL REFERENCES auth.scopes,
            owner_id uuid NOT NULL REFERENCES auth.users ("Id"),
            latest_version int NOT NULL DEFAULT 1 CHECK (latest_version>0),
            published_version int CHECK (published_version>0 AND published_version<=latest_version),
            created_at timestamptz NOT NULL DEFAULT clock_timestamp()
        );
        CREATE INDEX layouts_scope ON operations.layouts (scope_id, feature_id, layout_id);
        CREATE TABLE operations.layout_versions (
            layout_id uuid NOT NULL REFERENCES operations.layouts,
            version_no int NOT NULL CHECK (version_no>0),
            feature_version bigint NOT NULL CHECK (feature_version>0),
            title text NOT NULL CHECK (length(btrim(title)) BETWEEN 1 AND 200),
            template text NOT NULL CHECK (template='parcel-a4'),
            shape public.geometry(MultiPolygon,22992) NOT NULL,
            extent double precision[] NOT NULL CHECK (cardinality(extent)=4),
            legend text NOT NULL,
            north_arrow boolean NOT NULL DEFAULT true,
            created_by uuid NOT NULL REFERENCES auth.users ("Id"),
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (layout_id,version_no)
        );
        CREATE TABLE operations.layout_events (
            event_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            layout_id uuid NOT NULL,
            version_no int NOT NULL,
            actor_id uuid NOT NULL REFERENCES auth.users ("Id"),
            actor_name text NOT NULL,
            action text NOT NULL CHECK (action IN ('Publish','Export')),
            happened_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            FOREIGN KEY (layout_id,version_no) REFERENCES operations.layout_versions
        );
        ALTER TABLE operations.layouts ADD FOREIGN KEY (layout_id,latest_version)
            REFERENCES operations.layout_versions DEFERRABLE INITIALLY DEFERRED;
        ALTER TABLE operations.layouts ADD FOREIGN KEY (layout_id,published_version)
            REFERENCES operations.layout_versions;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
                GRANT SELECT, INSERT ON operations.layouts,operations.layout_versions,operations.layout_events TO hayyiz_api;
                GRANT UPDATE (latest_version,published_version) ON operations.layouts TO hayyiz_api;
                GRANT USAGE ON SEQUENCE operations.layout_events_event_id_seq TO hayyiz_api;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Layout versions and publication events use forward migrations.");
}
