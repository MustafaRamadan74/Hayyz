
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261201110000_ReviewSheetLinks")]
public sealed class ReviewSheetLinks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION review.stage_sheet_link(actor uuid, batch uuid, row_number integer, feature uuid)
        RETURNS TABLE(layer_id text, scope_id uuid, approved_version bigint, existing_rows uuid[], selected_row uuid)
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        DECLARE
            job records.sheet_imports%ROWTYPE;
            staged records.staged_sheet_rows%ROWTYPE;
            feature_version bigint;
            row_id uuid;
        BEGIN
            SELECT j.* INTO job FROM records.sheet_imports j
            WHERE j.import_id=batch AND j.imported_by=actor
              AND review.can_use(actor,j.scope_id,j.layer_id,feature,'ProposeEdit');
            IF NOT FOUND THEN RETURN; END IF;

            SELECT s.* INTO staged FROM records.staged_sheet_rows s WHERE s.import_id=batch AND s.row_no=row_number;
            IF NOT FOUND OR staged.match_value IS NULL THEN RETURN; END IF;

            SELECT r.version INTO feature_version
            FROM catalog.feature_read p JOIN gis.feature_registry r USING (feature_id)
            WHERE p.feature_id=feature AND p.layer_id=job.layer_id AND NOT r.archived
              AND btrim(p.attributes->>job.candidate_field)=staged.match_value
            FOR UPDATE OF r;
            IF NOT FOUND THEN RETURN; END IF;

            INSERT INTO records.sheets (sheet_id,name,layer_id)
            VALUES (batch,job.filename,job.layer_id) ON CONFLICT (sheet_id) DO NOTHING;
            INSERT INTO records.sheet_rows (sheet_id,layer_id,source_row_key,values_json)
            VALUES (batch,job.layer_id,row_number::text,staged.values_json)
            ON CONFLICT ON CONSTRAINT sheet_rows_sheet_id_source_row_key_key DO NOTHING;
            SELECT r.sheet_row_id INTO STRICT row_id FROM records.sheet_rows r
            WHERE r.sheet_id=batch AND r.layer_id=job.layer_id AND r.source_row_key=row_number::text;
            RETURN QUERY SELECT job.layer_id,job.scope_id,feature_version,review.feature_sheet_ids(feature),row_id;
        END $$;

        CREATE OR REPLACE FUNCTION review.can_link_sheets(layer text, scope uuid, row_ids uuid[]) RETURNS boolean
        LANGUAGE sql STABLE AS $$
            SELECT NOT EXISTS (
                SELECT FROM unnest(row_ids) AS selected(row_id)
                WHERE NOT EXISTS (
                    SELECT FROM records.sheet_rows s LEFT JOIN records.sheet_imports j ON j.import_id=s.sheet_id
                    WHERE s.sheet_row_id=selected.row_id AND s.layer_id=layer
                      AND (j.import_id IS NULL OR j.scope_id=scope)
                ) OR (
                    EXISTS (SELECT FROM records.feature_sheet_rows f WHERE f.sheet_row_id=selected.row_id)
                    AND NOT EXISTS (
                        SELECT FROM records.feature_sheet_rows f JOIN auth.feature_scopes s USING (feature_id)
                        WHERE f.sheet_row_id=selected.row_id AND s.scope_id=scope
                    )
                )
            );
        $$;

        REVOKE ALL ON FUNCTION review.stage_sheet_link(uuid,uuid,integer,uuid) FROM PUBLIC;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
                GRANT EXECUTE ON FUNCTION review.stage_sheet_link(uuid,uuid,integer,uuid) TO hayyiz_api;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Permanent sheet identities and their review links are retained through forward migrations.");
}
