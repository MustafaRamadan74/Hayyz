CREATE SCHEMA catalog;
CREATE SCHEMA records;

CREATE TABLE catalog.workspaces (
    workspace_id text PRIMARY KEY,
    label text NOT NULL
);
CREATE TABLE catalog.layers (
    layer_id text PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES catalog.workspaces,
    table_name text NOT NULL UNIQUE,
    label text NOT NULL,
    geometry_type text NOT NULL,
    srid integer NOT NULL,
    style jsonb NOT NULL
);
CREATE TABLE catalog.layer_fields (
    layer_id text NOT NULL REFERENCES catalog.layers,
    field_name text NOT NULL,
    ordinal integer NOT NULL,
    label text NOT NULL,
    field_type text NOT NULL,
    nullable boolean NOT NULL,
    domain_name text,
    source_metadata jsonb NOT NULL,
    PRIMARY KEY (layer_id, field_name),
    UNIQUE (layer_id, ordinal)
);
CREATE TABLE catalog.source_datasets (
    namespace text PRIMARY KEY CHECK (length(btrim(namespace)) > 0)
);
CREATE TABLE catalog.source_versions (
    namespace text NOT NULL REFERENCES catalog.source_datasets,
    fingerprint text NOT NULL CHECK (fingerprint ~ '^[0-9a-f]{64}$'),
    observed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (namespace, fingerprint)
);
CREATE TABLE gis.feature_registry (
    feature_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    layer_id text NOT NULL REFERENCES catalog.layers,
    object_id integer NOT NULL,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    archived boolean NOT NULL DEFAULT false,
    UNIQUE (layer_id, object_id),
    UNIQUE (layer_id, object_id, feature_id),
    UNIQUE (layer_id, feature_id)
);
CREATE TABLE gis.source_feature_keys (
    namespace text NOT NULL,
    layer_id text NOT NULL,
    source_oid integer NOT NULL,
    feature_id uuid NOT NULL,
    first_fingerprint text NOT NULL,
    PRIMARY KEY (namespace, layer_id, source_oid),
    FOREIGN KEY (namespace, first_fingerprint) REFERENCES catalog.source_versions,
    FOREIGN KEY (layer_id, feature_id) REFERENCES gis.feature_registry (layer_id, feature_id)
);
CREATE INDEX ON gis.source_feature_keys (feature_id);

INSERT INTO catalog.workspaces VALUES ('basemap', 'Basemap');
INSERT INTO catalog.layers
    (layer_id, workspace_id, table_name, label, geometry_type, srid, style)
VALUES
    ('cp_parcel', 'basemap', 'cp_parcel', 'Parcels', 'MultiPolygon', 22992, '{"stroke":"#246850"}'),
    ('au_setback_area', 'basemap', 'au_setback_area', 'Setback areas', 'MultiPolygon', 22992, '{"stroke":"#ae6546"}'),
    ('au_gross_land_area', 'basemap', 'au_gross_land_area', 'Gross land areas', 'MultiPolygon', 22992, '{"stroke":"#59774b"}'),
    ('au_district_project', 'basemap', 'au_district_project', 'District projects', 'MultiPolygon', 22992, '{"stroke":"#456e9c"}'),
    ('au_cluster', 'basemap', 'au_cluster', 'Clusters', 'MultiPolygon', 22992, '{"stroke":"#766393"}');

CREATE FUNCTION gis.assign_feature_identity() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'UPDATE' THEN
        IF (NEW.feature_id, NEW.layer_id, NEW."OBJECTID")
            IS DISTINCT FROM (OLD.feature_id, OLD.layer_id, OLD."OBJECTID") THEN
            RAISE EXCEPTION 'Feature identity is immutable' USING ERRCODE = '23514';
        END IF;
        RETURN NEW;
    END IF;
    IF NEW.layer_id <> TG_ARGV[0] OR NEW.feature_id IS NOT NULL THEN
        RAISE EXCEPTION 'Feature identity is assigned by its physical layer' USING ERRCODE = '23514';
    END IF;
    INSERT INTO gis.feature_registry (layer_id, object_id) VALUES (TG_ARGV[0], NEW."OBJECTID")
    RETURNING feature_id INTO NEW.feature_id;
    RETURN NEW;
END $$;

CREATE FUNCTION gis.remove_feature_identity() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    DELETE FROM gis.feature_registry WHERE feature_id = OLD.feature_id;
    RETURN OLD;
END $$;

DO $$
DECLARE layer record;
BEGIN
    FOR layer IN SELECT layer_id, table_name FROM catalog.layers ORDER BY table_name LOOP
        EXECUTE format('LOCK TABLE gis.%I IN ACCESS EXCLUSIVE MODE', layer.table_name);
        EXECUTE format('ALTER TABLE gis.%I ADD COLUMN feature_id uuid,
            ADD COLUMN layer_id text NOT NULL DEFAULT %L', layer.table_name, layer.layer_id);
        EXECUTE format('INSERT INTO gis.feature_registry (layer_id, object_id)
            SELECT %L, "OBJECTID" FROM gis.%I', layer.layer_id, layer.table_name);
        EXECUTE format('UPDATE gis.%I p SET feature_id = r.feature_id FROM gis.feature_registry r
            WHERE r.layer_id = %L AND r.object_id = p."OBJECTID"', layer.table_name, layer.layer_id);
        EXECUTE format('ALTER TABLE gis.%I ALTER COLUMN feature_id SET NOT NULL,
            ADD CHECK (layer_id = %L), ADD UNIQUE (feature_id),
            ADD FOREIGN KEY (layer_id, "OBJECTID", feature_id) REFERENCES gis.feature_registry
                (layer_id, object_id, feature_id)', layer.table_name, layer.layer_id);
        EXECUTE format('CREATE TRIGGER feature_identity BEFORE INSERT OR UPDATE ON gis.%I
            FOR EACH ROW EXECUTE FUNCTION gis.assign_feature_identity(%L)', layer.table_name, layer.layer_id);
        EXECUTE format('CREATE TRIGGER feature_identity_delete AFTER DELETE ON gis.%I
            FOR EACH ROW EXECUTE FUNCTION gis.remove_feature_identity()', layer.table_name);
    END LOOP;
END $$;

CREATE TABLE records.sheets (
    sheet_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL CHECK (length(btrim(name)) > 0),
    layer_id text NOT NULL REFERENCES catalog.layers,
    UNIQUE (sheet_id, layer_id)
);
CREATE TABLE records.sheet_rows (
    sheet_row_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    sheet_id uuid NOT NULL,
    layer_id text NOT NULL,
    source_row_key text NOT NULL,
    legacy_sheet_id text,
    values_json jsonb NOT NULL DEFAULT '{}',
    UNIQUE (sheet_id, source_row_key),
    UNIQUE (sheet_row_id, layer_id),
    FOREIGN KEY (sheet_id, layer_id) REFERENCES records.sheets (sheet_id, layer_id)
);
CREATE TABLE records.feature_sheet_rows (
    sheet_row_id uuid NOT NULL,
    layer_id text NOT NULL,
    feature_id uuid NOT NULL,
    confirmed_by text NOT NULL CHECK (length(btrim(confirmed_by)) > 0),
    confirmed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (sheet_row_id, feature_id),
    FOREIGN KEY (sheet_row_id, layer_id) REFERENCES records.sheet_rows (sheet_row_id, layer_id),
    FOREIGN KEY (layer_id, feature_id) REFERENCES gis.feature_registry (layer_id, feature_id)
);
CREATE INDEX ON records.feature_sheet_rows (feature_id);
DO $$
DECLARE match_layers text;
BEGIN
    SELECT string_agg(format('SELECT layer_id, feature_id, "ID_sheets" AS legacy_sheet_id FROM gis.%I',
                             l.table_name), ' UNION ALL ' ORDER BY l.table_name)
    INTO match_layers
    FROM catalog.layers l
    JOIN information_schema.columns c ON c.table_schema = 'gis' AND c.table_name = l.table_name
    WHERE c.column_name = 'ID_sheets';
    EXECUTE 'CREATE VIEW records.legacy_sheet_keys AS ' || match_layers;
    FOR match_layers IN
        SELECT l.table_name FROM catalog.layers l JOIN information_schema.columns c
        ON c.table_schema = 'gis' AND c.table_name = l.table_name WHERE c.column_name = 'ID_sheets'
    LOOP
        EXECUTE format('CREATE INDEX %I ON gis.%I ("ID_sheets")', match_layers || '_legacy_sheet_idx', match_layers);
    END LOOP;
END $$;

CREATE VIEW records.sheet_match_review AS
SELECT r.sheet_row_id, r.sheet_id, r.layer_id, r.source_row_key, r.legacy_sheet_id,
       COALESCE(c.ids, ARRAY[]::uuid[]) AS candidate_feature_ids,
       CASE cardinality(c.ids) WHEN 1 THEN 'single_candidate'
            ELSE CASE WHEN c.ids IS NULL THEN 'unmatched' ELSE 'ambiguous' END END AS status
FROM records.sheet_rows r
LEFT JOIN LATERAL (
    SELECT array_agg(k.feature_id ORDER BY k.feature_id) AS ids
    FROM records.legacy_sheet_keys k
    JOIN gis.feature_registry f ON f.feature_id = k.feature_id AND NOT f.archived
    WHERE k.layer_id = r.layer_id AND k.legacy_sheet_id = r.legacy_sheet_id
      AND btrim(r.legacy_sheet_id) <> ''
) c ON true
WHERE NOT EXISTS (SELECT FROM records.feature_sheet_rows link WHERE link.sheet_row_id = r.sheet_row_id);
