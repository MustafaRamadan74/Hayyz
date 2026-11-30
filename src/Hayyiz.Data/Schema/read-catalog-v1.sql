CREATE FUNCTION catalog.search_key(value text) RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE
AS $$ SELECT regexp_replace(lower(coalesce(value,'')), '[^[:alnum:]]+', '', 'g') $$;

CREATE VIEW catalog.feature_read AS
SELECT p.feature_id,p.layer_id,p."OBJECTID",p.parcel_number AS label,p.district_name AS district,
       p.project_name AS project,p."Shape" AS shape,to_jsonb(p)-'Shape'-'feature_id'-'layer_id' AS attributes
FROM gis.cp_parcel p
UNION ALL
SELECT p.feature_id,p.layer_id,p."OBJECTID",p.parcel_number,NULL,NULL,p."Shape",to_jsonb(p)-'Shape'-'feature_id'-'layer_id'
FROM gis.au_setback_area p
UNION ALL
SELECT p.feature_id,p.layer_id,p."OBJECTID",p.parcel_number,NULL,NULL,p."Shape",to_jsonb(p)-'Shape'-'feature_id'-'layer_id'
FROM gis.au_gross_land_area p
UNION ALL
SELECT p.feature_id,p.layer_id,p."OBJECTID",p.name,NULL,p.project_name,p."Shape",to_jsonb(p)-'Shape'-'feature_id'-'layer_id'
FROM gis.au_district_project p
UNION ALL
SELECT p.feature_id,p.layer_id,p."OBJECTID",p.name,NULL,NULL,p."Shape",to_jsonb(p)-'Shape'-'feature_id'-'layer_id'
FROM gis.au_cluster p;

CREATE INDEX cp_parcel_read_gist ON gis.cp_parcel USING gist ("Shape");
CREATE INDEX au_setback_area_read_gist ON gis.au_setback_area USING gist ("Shape");
CREATE INDEX au_gross_land_area_read_gist ON gis.au_gross_land_area USING gist ("Shape");
CREATE INDEX au_district_project_read_gist ON gis.au_district_project USING gist ("Shape");
CREATE INDEX au_cluster_read_gist ON gis.au_cluster USING gist ("Shape");

CREATE TABLE records.sheet_imports (
    import_id uuid PRIMARY KEY,
    imported_by uuid NOT NULL REFERENCES auth.users ("Id"),
    layer_id text NOT NULL REFERENCES catalog.layers,
    scope_id uuid NOT NULL REFERENCES auth.scopes,
    filename text NOT NULL,
    worksheet text,
    source_key text NOT NULL,
    candidate_field text NOT NULL,
    row_count integer NOT NULL CHECK (row_count BETWEEN 1 AND 1000),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    FOREIGN KEY (layer_id,candidate_field) REFERENCES catalog.layer_fields (layer_id,field_name)
);
CREATE INDEX ON records.sheet_imports (imported_by,created_at DESC);
CREATE TABLE records.staged_sheet_rows (
    import_id uuid NOT NULL REFERENCES records.sheet_imports ON DELETE CASCADE,
    row_no integer NOT NULL CHECK (row_no > 1),
    match_value text,
    values_json jsonb NOT NULL CHECK (jsonb_typeof(values_json)='object'),
    PRIMARY KEY (import_id,row_no)
);

DO $$
BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT USAGE ON SCHEMA records, ref TO hayyiz_api;
        GRANT SELECT ON catalog.feature_read, catalog.layer_fields, ref.primary_use, ref.secondary_use,
            records.sheets, records.sheet_rows, records.feature_sheet_rows TO hayyiz_api;
        GRANT SELECT,INSERT ON records.sheet_imports,records.staged_sheet_rows TO hayyiz_api;
    END IF;
END $$;
