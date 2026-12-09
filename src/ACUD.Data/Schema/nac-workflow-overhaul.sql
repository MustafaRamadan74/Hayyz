-- NAC Data Relocation (EPSG:22992), >=90% Parcel Fill, Direct Removal Governance,
-- Selective Import Replacement, Enhanced Dashboard Summary & Board Access Overhaul.

INSERT INTO ref.primary_use (code, label) VALUES
    (1, 'سكني'),
    (2, 'سكني مختلط'),
    (3, 'تجاري'),
    (4, 'خدمات دينية'),
    (5, 'خدمات تعليمية'),
    (6, 'خدمات صحية'),
    (12, 'مرافق'),
    (13, 'خدمات إدارية'),
    (25, 'حديقة خاصة'),
    (41, 'أراضى فضاء')
ON CONFLICT (code) DO NOTHING;

INSERT INTO ref.secondary_use (code, label) VALUES
    (100, 'سكنى مختلط'),
    (101, 'اسكان فيلات منفصلة'),
    (105, 'منطقة عمارات'),
    (201, 'سكنى تجارى'),
    (301, 'محلات تجارية'),
    (401, 'زاوية للصلاة'),
    (501, 'حضانة او رياض اطفال'),
    (520, 'كلية'),
    (601, 'وحدة طب الأسرة'),
    (1216, 'غرفة اتصالات رئيسية'),
    (1217, 'غرفة اتصالات'),
    (1218, 'غرفة كهرباء'),
    (1301, 'مقر مجلس النواب'),
    (1320, 'شركات كمبيوتر'),
    (40001, 'محطة طاقة الرياح'),
    (40002, 'محطة توليد الطاقة الشمسية')
ON CONFLICT (code) DO NOTHING;

-- 1. Ensure all View-authorized accounts can open/preview/download parcel documents.
CREATE OR REPLACE FUNCTION docs.can_open_feature_version(feature uuid, document uuid, source_version int, actor uuid)
RETURNS boolean LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
    SELECT operations.version_available(document, source_version)
       AND docs.feature_has_grant(feature, actor, 'View');
$$;

-- 2. Activate core operational users, retire *02 duplicates, and harmonize Scopes A & B grants (incl. board01 & UseAssistant).
UPDATE auth.users
SET "IsActive" = true
WHERE "UserName" IN ('clerk01', 'editor01', 'reviewer01', 'sysadmin01', 'planning01', 'board01')
  AND "IsActive" = false;

UPDATE auth.users
SET "IsActive" = false
WHERE "UserName" IN ('clerk02', 'editor02', 'reviewer02', 'sysadmin02', 'planning02', 'board02')
  AND "IsActive" = true;

DELETE FROM auth.access_grants
WHERE user_id = 'a6000000-0000-4000-8000-00000000000b'::uuid
  AND action IN ('ProposeEdit', 'Review', 'PublishLayer', 'ManageUsers', 'DecideRemoval', 'UploadDocument', 'UploadPlanningSource');

WITH active_grants(user_id, actions) AS (VALUES
    ('a6000000-0000-4000-8000-000000000001'::uuid, ARRAY['View','Export','UploadDocument','ReadSource','UseAssistant']),
    ('a6000000-0000-4000-8000-000000000003'::uuid, ARRAY['View','Export','ProposeEdit','ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000005'::uuid, ARRAY['View','Review','PublishLayer','ReadSource','UseAssistant','ManageLayout','PublishLayout']),
    ('a6000000-0000-4000-8000-000000000007'::uuid, ARRAY['View','ManageUsers','DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000009'::uuid, ARRAY['View','UploadPlanningSource','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-00000000000b'::uuid, ARRAY['View','Export','ReadSource','UseAssistant'])
)
INSERT INTO auth.access_grants (user_id, layer_id, scope_id, action, granted_by)
SELECT ag.user_id, l.layer_id, s.scope_id, a.action, 'a6000000-0000-4000-8000-000000000007'::uuid
FROM active_grants ag
JOIN auth.users u ON u."Id" = ag.user_id AND u."IsActive"
JOIN auth.users admin_user ON admin_user."Id" = 'a6000000-0000-4000-8000-000000000007'::uuid
CROSS JOIN catalog.layers l
JOIN auth.scopes s ON s.code IN ('A', 'B')
CROSS JOIN LATERAL unnest(ag.actions) AS a(action)
ON CONFLICT DO NOTHING;

-- 3. Direct feature removal request workflow (any View user requests, Administrator decides).
CREATE TABLE IF NOT EXISTS operations.feature_removal_requests (
    removal_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    feature_id uuid NOT NULL REFERENCES gis.feature_registry,
    layer_id text NOT NULL,
    scope_id uuid REFERENCES auth.scopes,
    base_version bigint NOT NULL,
    requested_by uuid NOT NULL REFERENCES auth.users ("Id"),
    requested_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    reason text NOT NULL CHECK (length(btrim(reason)) > 0),
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'approved', 'rejected')),
    decided_by uuid REFERENCES auth.users ("Id"),
    decided_at timestamptz,
    decision_reason text
);

CREATE UNIQUE INDEX IF NOT EXISTS feature_removal_pending_unique
    ON operations.feature_removal_requests (feature_id)
    WHERE status = 'pending';

CREATE INDEX IF NOT EXISTS feature_removal_status_idx
    ON operations.feature_removal_requests (status, requested_at DESC);

CREATE OR REPLACE FUNCTION operations.guard_feature_archive() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF NEW.archived AND NOT OLD.archived
       AND NOT EXISTS (
           SELECT FROM operations.archive_entries a
           JOIN operations.removals r USING (request_id)
           JOIN review.change_requests review_request USING (request_id)
           WHERE a.entity_kind = 'Feature' AND a.feature_id = NEW.feature_id
             AND (a.snapshot->>'baseVersion')::bigint = OLD.version
             AND r.decision = 'Approved' AND r.archived_at IS NOT NULL
             AND review_request.status = 'submitted'
       )
       AND NOT EXISTS (
           SELECT FROM operations.feature_removal_requests fr
           WHERE fr.feature_id = NEW.feature_id
             AND fr.status = 'approved'
             AND fr.decided_by IS NOT NULL
             AND fr.base_version = OLD.version
       ) THEN
        RAISE EXCEPTION 'An approved removal plan is required' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION operations.request_direct_removal(p_feature_id uuid, p_actor uuid, p_reason text)
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, auth, gis, docs, operations, pg_temp AS $$
DECLARE
    v_layer text;
    v_version bigint;
    v_archived boolean;
    v_scope uuid;
    v_removal_id uuid;
BEGIN
    IF nullif(btrim(p_reason), '') IS NULL THEN
        RAISE EXCEPTION 'Supply a reason for the removal request.' USING ERRCODE = '22023';
    END IF;

    SELECT f.layer_id, f.version, f.archived INTO v_layer, v_version, v_archived
    FROM gis.feature_registry f WHERE f.feature_id = p_feature_id FOR UPDATE;
    IF NOT FOUND OR v_archived THEN
        RETURN NULL;
    END IF;

    IF NOT docs.feature_has_grant(p_feature_id, p_actor, 'View') THEN
        RAISE EXCEPTION 'View permission required to request feature removal.' USING ERRCODE = '42501';
    END IF;

    IF EXISTS (SELECT FROM operations.feature_removal_requests fr WHERE fr.feature_id = p_feature_id AND fr.status = 'pending') THEN
        RAISE EXCEPTION 'A pending removal request already exists for this feature.' USING ERRCODE = '40001';
    END IF;

    SELECT fs.scope_id INTO v_scope
    FROM auth.feature_scopes fs
    JOIN auth.effective_grants g ON g.scope_id = fs.scope_id AND g.layer_id = v_layer AND g.user_id = p_actor AND g.action = 'View'
    WHERE fs.feature_id = p_feature_id
    ORDER BY fs.scope_id
    LIMIT 1;

    INSERT INTO operations.feature_removal_requests (feature_id, layer_id, scope_id, base_version, requested_by, reason)
    VALUES (p_feature_id, v_layer, v_scope, v_version, p_actor, btrim(p_reason))
    RETURNING removal_id INTO v_removal_id;

    RETURN v_removal_id;
END $$;

CREATE OR REPLACE FUNCTION operations.decide_direct_removal(p_removal_id uuid, p_actor uuid, p_approve boolean, p_reason text)
RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, auth, gis, operations, pg_temp AS $$
DECLARE
    v_req operations.feature_removal_requests%ROWTYPE;
    v_version bigint;
    v_archived boolean;
BEGIN
    IF nullif(btrim(p_reason), '') IS NULL THEN
        RETURN false;
    END IF;

    SELECT * INTO v_req FROM operations.feature_removal_requests WHERE removal_id = p_removal_id FOR UPDATE;
    IF NOT FOUND OR v_req.status <> 'pending' THEN
        RETURN false;
    END IF;

    IF v_req.scope_id IS NOT NULL AND NOT EXISTS (
        SELECT FROM auth.effective_grants g
        WHERE g.user_id = p_actor AND g.layer_id = v_req.layer_id AND g.scope_id = v_req.scope_id AND g.action = 'DecideRemoval'
    ) THEN
        RETURN false;
    END IF;

    IF v_req.scope_id IS NULL AND NOT EXISTS (
        SELECT FROM auth.effective_grants g WHERE g.user_id = p_actor AND g.action = 'DecideRemoval'
    ) THEN
        RETURN false;
    END IF;

    SELECT f.version, f.archived INTO v_version, v_archived
    FROM gis.feature_registry f WHERE f.feature_id = v_req.feature_id FOR UPDATE;
    IF NOT FOUND THEN
        RETURN false;
    END IF;

    IF p_approve THEN
        IF v_archived OR v_version <> v_req.base_version THEN
            RETURN false;
        END IF;
        PERFORM set_config('hayyiz.actor_id', p_actor::text, true);
        UPDATE operations.feature_removal_requests
        SET status = 'approved', decided_by = p_actor, decided_at = clock_timestamp(), decision_reason = btrim(p_reason)
        WHERE removal_id = p_removal_id;

        UPDATE gis.feature_registry
        SET archived = true, version = version + 1
        WHERE feature_id = v_req.feature_id;
    ELSE
        UPDATE operations.feature_removal_requests
        SET status = 'rejected', decided_by = p_actor, decided_at = clock_timestamp(), decision_reason = btrim(p_reason)
        WHERE removal_id = p_removal_id;
    END IF;

    RETURN true;
END $$;

REVOKE ALL ON FUNCTION operations.request_direct_removal(uuid, uuid, text) FROM PUBLIC;
REVOKE ALL ON FUNCTION operations.decide_direct_removal(uuid, uuid, boolean, text) FROM PUBLIC;

-- 4. Shapefile / FileGDB Import Extensions (10,000 rows + Selective Replace Matching).
DO $$
DECLARE
    con text;
BEGIN
    FOR con IN
        SELECT conname FROM pg_constraint
        WHERE conrelid = 'imports.jobs'::regclass
          AND contype = 'c'
          AND pg_get_constraintdef(oid) LIKE '%source_total%'
    LOOP
        EXECUTE format('ALTER TABLE imports.jobs DROP CONSTRAINT %I', con);
    END LOOP;

    FOR con IN
        SELECT conname FROM pg_constraint
        WHERE conrelid = 'imports.published_features'::regclass
          AND contype = 'u'
    LOOP
        EXECUTE format('ALTER TABLE imports.published_features DROP CONSTRAINT %I', con);
    END LOOP;
END $$;

ALTER TABLE imports.jobs
    ADD COLUMN IF NOT EXISTS replace_matching boolean NOT NULL DEFAULT false,
    ADD CHECK (source_total BETWEEN 1 AND 10000);

ALTER TABLE imports.staged_features
    ADD COLUMN IF NOT EXISTS matched_feature_id uuid REFERENCES gis.feature_registry;

ALTER TABLE imports.published_features
    ADD COLUMN IF NOT EXISTS operation text NOT NULL DEFAULT 'create',
    ADD COLUMN IF NOT EXISTS published_version bigint NOT NULL DEFAULT 1;

CREATE OR REPLACE FUNCTION imports.comparison(target uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
    SELECT jsonb_build_object(
        'jobId', j.job_id,
        'name', coalesce(j.requested_layer_name, l.label, j.target_layer_id),
        'layerId', coalesce(j.published_layer_id, j.target_layer_id, 'imp_' || j.layer_key),
        'authorityLayerId', j.authority_layer_id,
        'createsLayer', j.requested_layer_name IS NOT NULL,
        'replaceMatching', j.replace_matching,
        'geometryType', j.geometry_type,
        'total', j.source_total,
        'accepted', c.accepted,
        'replacing', c.replacing,
        'inserting', c.inserting,
        'rejected', c.rejected,
        'duplicate', c.duplicate,
        'mapping', j.field_mapping
    )
    FROM imports.jobs j
    LEFT JOIN catalog.layers l ON l.layer_id = j.target_layer_id
    CROSS JOIN LATERAL (
        SELECT count(*) FILTER (WHERE status = 'ready') AS accepted,
               count(*) FILTER (WHERE status = 'ready' AND matched_feature_id IS NOT NULL) AS replacing,
               count(*) FILTER (WHERE status = 'ready' AND matched_feature_id IS NULL) AS inserting,
               count(*) FILTER (WHERE status = 'rejected') AS rejected,
               count(*) FILTER (WHERE status = 'duplicate') AS duplicate
        FROM imports.staged_features s WHERE s.job_id = j.job_id
    ) c
    WHERE j.publish_request_id = target AND j.scope_id IS NOT NULL;
$$;

CREATE OR REPLACE FUNCTION imports.review_items(target uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
    SELECT jsonb_agg(jsonb_build_object(
        'itemId', md5(s.job_id::text || ':' || s.source_row)::uuid,
        'label', coalesce(s.mapped_values->>j.label_field, s.mapped_values->>j.key_field, existing.label, 'Row ' || s.source_row),
        'layerId', coalesce(j.published_layer_id, j.target_layer_id, 'imp_' || j.layer_key),
        'featureId', s.matched_feature_id,
        'publishedFeatureId', f.feature_id,
        'operation', CASE WHEN s.matched_feature_id IS NOT NULL THEN 'update' ELSE 'create' END,
        'srid', 22992,
        'baseVersion', reg.version,
        'currentVersion', reg.version,
        'base', CASE WHEN existing.feature_id IS NOT NULL THEN jsonb_build_object(
            'attributes', existing.attributes,
            'geometryEwkbHex', encode(public.ST_AsEWKB(existing.shape), 'hex'),
            'sheetRowIds', '[]'::jsonb,
            'archived', reg.archived
        ) ELSE NULL END,
        'current', CASE WHEN existing.feature_id IS NOT NULL THEN jsonb_build_object(
            'attributes', existing.attributes,
            'geometryEwkbHex', encode(public.ST_AsEWKB(existing.shape), 'hex'),
            'sheetRowIds', '[]'::jsonb,
            'archived', reg.archived
        ) ELSE NULL END,
        'stale', false,
        'changedAttributes', ARRAY(SELECT jsonb_object_keys(s.mapped_values)),
        'geometryChanged', true,
        'sheetLinksChanged', false,
        'proposed', jsonb_build_object(
            'attributes', s.mapped_values,
            'geometryEwkbHex', encode(public.ST_AsEWKB(s.shape), 'hex'),
            'sheetRowIds', '[]'::jsonb,
            'archived', false
        )
    ) ORDER BY s.source_row)
    FROM imports.jobs j
    JOIN LATERAL (
        SELECT * FROM imports.staged_features a
        WHERE a.job_id = j.job_id AND a.status = 'ready'
        ORDER BY a.source_row LIMIT 25
    ) s ON true
    LEFT JOIN imports.published_features f ON f.job_id = s.job_id AND f.source_row = s.source_row
    LEFT JOIN gis.feature_registry reg ON reg.feature_id = s.matched_feature_id
    LEFT JOIN catalog.feature_read existing ON existing.feature_id = s.matched_feature_id
    WHERE j.publish_request_id = target AND j.scope_id IS NOT NULL;
$$;

CREATE OR REPLACE FUNCTION imports.publish(target uuid, actor uuid, reason text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    request review.change_requests%ROWTYPE;
    job imports.jobs%ROWTYPE;
    row_data imports.staged_features%ROWTYPE;
    layer catalog.layers%ROWTYPE;
    target_layer text;
    columns text;
    assignments text;
    new_id uuid;
    new_version bigint;
    attributes jsonb;
BEGIN
    SELECT * INTO request FROM review.change_requests WHERE request_id = target FOR UPDATE;
    SELECT * INTO job FROM imports.jobs WHERE publish_request_id = target AND scope_id IS NOT NULL FOR UPDATE;
    IF NOT FOUND OR request.proposer_id = actor OR NOT review.request_access(target, actor, 'Review') OR
        (job.requested_layer_name IS NOT NULL AND NOT review.can_use(actor, job.scope_id, job.authority_layer_id, NULL, 'PublishLayer'))
    THEN RAISE EXCEPTION 'Scoped reviewer or layer publication grant required.' USING ERRCODE = '42501'; END IF;
    IF request.status = 'approved' AND request.reviewer_id = actor AND job.status = 'published' THEN RETURN false; END IF;
    IF request.status <> 'submitted' OR job.status <> 'submitted' OR NOT job.configured THEN
        RAISE EXCEPTION 'This import is no longer awaiting publication.' USING ERRCODE = '23514';
    END IF;
    IF NOT EXISTS (SELECT FROM imports.staged_features s WHERE s.job_id = job.job_id AND s.status = 'ready') THEN
        RAISE EXCEPTION 'The import has no accepted features.' USING ERRCODE = '23514';
    END IF;

    PERFORM set_config('hayyiz.actor_id', actor::text, true);
    target_layer := coalesce(job.target_layer_id, 'imp_' || job.layer_key);
    IF job.target_layer_id IS NULL THEN
        target_layer := imports.register_layer(job, actor);
    END IF;
    SELECT * INTO STRICT layer FROM catalog.layers l WHERE l.layer_id = target_layer;

    IF NOT job.replace_matching AND EXISTS (
        SELECT FROM imports.staged_features s
        WHERE s.job_id = job.job_id AND s.status = 'ready'
          AND s.matched_feature_id IS NULL
          AND imports.row_exists(target_layer, job.scope_id, job.key_field, s.source_key, s.row_fingerprint)
    ) THEN
        RAISE EXCEPTION 'An accepted feature now duplicates a published feature. Recheck the staging job.' USING ERRCODE = '40001';
    END IF;

    FOR row_data IN
        SELECT s.* FROM imports.staged_features s WHERE s.job_id = job.job_id AND s.status = 'ready' ORDER BY s.source_row
    LOOP
        attributes := review.validate_attributes(target_layer, row_data.mapped_values) ||
            coalesce(review.geometry_measures(target_layer, row_data.shape), '{}'::jsonb);

        IF row_data.matched_feature_id IS NOT NULL AND job.replace_matching THEN
            SELECT string_agg(format('%1$I = patch.%1$I', key), ', ' ORDER BY key)
            INTO assignments FROM jsonb_object_keys(attributes) k(key);

            EXECUTE format(
                'UPDATE gis.%1$I f SET %2$s FROM jsonb_populate_record(NULL::gis.%1$I, $1) patch WHERE f.feature_id = $3',
                layer.table_name,
                concat_ws(', ', assignments, '"Shape" = $2')
            ) USING attributes, row_data.shape, row_data.matched_feature_id;

            UPDATE gis.feature_registry
            SET version = version + 1
            WHERE feature_id = row_data.matched_feature_id AND NOT archived
            RETURNING version INTO new_version;

            INSERT INTO imports.published_features (job_id, source_row, feature_id, layer_id, scope_id, row_fingerprint, operation, published_version)
            VALUES (job.job_id, row_data.source_row, row_data.matched_feature_id, target_layer, job.scope_id,
                    coalesce(row_data.row_fingerprint, ''::bytea), 'update', coalesce(new_version, 1));
        ELSE
            SELECT string_agg(format('%I', key), ',' ORDER BY key)
            INTO columns FROM jsonb_object_keys(attributes) k(key);

            IF columns IS NULL THEN
                EXECUTE format('INSERT INTO gis.%I ("Shape") VALUES ($1) RETURNING feature_id', layer.table_name)
                    INTO new_id USING row_data.shape;
            ELSE
                EXECUTE format('INSERT INTO gis.%1$I ("Shape",%2$s)
                    SELECT $1,%2$s FROM jsonb_populate_record(NULL::gis.%1$I,$2) RETURNING feature_id',
                    layer.table_name, columns)
                    INTO new_id USING row_data.shape, attributes;
            END IF;

            INSERT INTO auth.feature_scopes (feature_id, scope_id) VALUES (new_id, job.scope_id) ON CONFLICT DO NOTHING;
            INSERT INTO imports.published_features (job_id, source_row, feature_id, layer_id, scope_id, row_fingerprint, operation, published_version)
            VALUES (job.job_id, row_data.source_row, new_id, target_layer, job.scope_id, row_data.row_fingerprint, 'create', 1);
        END IF;
    END LOOP;

    UPDATE imports.jobs SET status = 'published', published_layer_id = target_layer, updated_at = clock_timestamp() WHERE job_id = job.job_id;
    UPDATE review.change_requests SET status = 'approved', reviewer_id = actor, decided_at = clock_timestamp(), decision_reason = reason
    WHERE request_id = target;
    RETURN true;
END $$;

DO $$ BEGIN
        IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_import_publisher') THEN
        GRANT SELECT, INSERT, UPDATE ON gis.cp_parcel, gis.au_cluster, gis.au_setback_area, gis.au_gross_land_area, gis.au_district_project
            TO hayyiz_import_publisher;
        GRANT UPDATE (version) ON gis.feature_registry TO hayyiz_import_publisher;
        BEGIN
            EXECUTE 'ALTER FUNCTION imports.publish(uuid,uuid,text) OWNER TO hayyiz_import_publisher';
        EXCEPTION WHEN insufficient_privilege THEN
            NULL;
        END;
    END IF;
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
        GRANT EXECUTE ON FUNCTION operations.request_direct_removal(uuid, uuid, text) TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION operations.decide_direct_removal(uuid, uuid, boolean, text) TO hayyiz_api;
        GRANT SELECT ON operations.feature_removal_requests TO hayyiz_api;
        GRANT SELECT, INSERT ON imports.jobs, imports.staged_features, imports.proposed_layer_fields TO hayyiz_api;
        GRANT UPDATE (replace_matching, status, source_crs, source_encoding, geometry_type, source_total, dropped_dimensions, preview_revision,
            configured, error_details, source_fields, field_mapping, key_field, label_field, publish_request_id, updated_at)
            ON imports.jobs TO hayyiz_api;
        GRANT UPDATE (mapped_values, shape, status, errors, source_key, row_fingerprint, matched_feature_id)
            ON imports.staged_features TO hayyiz_api;
    END IF;
END $$;

-- 5. Relocate all parcels & auxiliary geometries to New Administrative Capital (EPSG:22992, X=686000..686700, Y=811200..811600)
-- and populate >=55 of 59 cp_parcel columns with authentic NAC attributes.
WITH city_relocate AS (
    SELECT
        p.feature_id,
        substring(k.fixture_key FROM 'city50-([0-9]+)$')::int AS n,
        (substring(k.fixture_key FROM 'city50-([0-9]+)$')::int - 1) % 25 AS cell,
        CASE WHEN substring(k.fixture_key FROM 'city50-([0-9]+)$')::int <= 25 THEN 'A' ELSE 'B' END AS scope_code,
        686000 + ((substring(k.fixture_key FROM 'city50-([0-9]+)$')::int - 1) / 25) * 340
               + ((substring(k.fixture_key FROM 'city50-([0-9]+)$')::int - 1) % 5) * 65 AS x,
        811200 + (((substring(k.fixture_key FROM 'city50-([0-9]+)$')::int - 1) % 25) / 5) * 65 AS y
    FROM gis.cp_parcel p
    JOIN demo.feature_keys k USING (feature_id)
    WHERE k.fixture_key ~ '^city50-[0-9]+$'
),
city_shapes AS (
    SELECT
        feature_id, n, cell, scope_code,
        public.ST_MakeEnvelope(x, y, x + 56, y + (CASE WHEN cell IN (0, 1) THEN 42 ELSE 44 + (cell % 6) * 3 END), 22992) AS outer_shape,
        x, y
    FROM city_relocate
),
city_multi AS (
    SELECT
        feature_id, n, cell, scope_code,
        public.ST_Multi(
            CASE
                WHEN cell = 5 THEN public.ST_Difference(outer_shape, public.ST_MakeEnvelope(x + 14, y + 12, x + 28, y + 26, 22992))
                WHEN cell = 6 THEN public.ST_Collect(public.ST_MakeEnvelope(x, y, x + 25, y + 44, 22992), public.ST_MakeEnvelope(x + 30, y, x + 56, y + 44, 22992))
                ELSE outer_shape
            END
        ) AS nac_shape
    FROM city_shapes
)
UPDATE gis.cp_parcel p
SET "Shape" = cm.nac_shape,
    parcel_number = 'NAC-' || cm.scope_code || '-' || lpad((cm.cell + 1)::text, 2, '0')
FROM city_multi cm
WHERE p.feature_id = cm.feature_id
  AND (public.ST_XMin(p."Shape") < 680000 OR p.parcel_number LIKE 'CITY-%');

-- Translate any remaining non-NAC parcels (e.g., demo-small) cleanly into NAC block without breaking relative area/ring topology.
UPDATE gis.cp_parcel
SET "Shape" = CASE
    WHEN public.ST_XMin("Shape") < 655000 THEN public.ST_Translate("Shape", 36000, 61200)
    ELSE public.ST_Translate("Shape", 25000, 51200)
END
WHERE "Shape" IS NOT NULL
  AND public.ST_XMin("Shape") < 680000;

UPDATE gis.au_setback_area
SET "Shape" = CASE WHEN public.ST_XMin("Shape") < 655000 THEN public.ST_Translate("Shape", 36000, 61200) ELSE public.ST_Translate("Shape", 25000, 51200) END
WHERE "Shape" IS NOT NULL AND public.ST_XMin("Shape") < 680000;

UPDATE gis.au_gross_land_area
SET "Shape" = CASE WHEN public.ST_XMin("Shape") < 655000 THEN public.ST_Translate("Shape", 36000, 61200) ELSE public.ST_Translate("Shape", 25000, 51200) END
WHERE "Shape" IS NOT NULL AND public.ST_XMin("Shape") < 680000;

UPDATE gis.au_district_project
SET "Shape" = CASE WHEN public.ST_XMin("Shape") < 655000 THEN public.ST_Translate("Shape", 36000, 61200) ELSE public.ST_Translate("Shape", 25000, 51200) END
WHERE "Shape" IS NOT NULL AND public.ST_XMin("Shape") < 680000;

UPDATE gis.au_cluster
SET "Shape" = CASE WHEN public.ST_XMin("Shape") < 655000 THEN public.ST_Translate("Shape", 36000, 61200) ELSE public.ST_Translate("Shape", 25000, 51200) END
WHERE "Shape" IS NOT NULL AND public.ST_XMin("Shape") < 680000;

ALTER TABLE review.change_items DISABLE TRIGGER guard_change_items;
UPDATE review.change_items
SET proposed_shape = CASE WHEN public.ST_XMin(proposed_shape) < 655000 THEN public.ST_Translate(proposed_shape, 36000, 61200) ELSE public.ST_Translate(proposed_shape, 25000, 51200) END
WHERE proposed_shape IS NOT NULL AND public.ST_XMin(proposed_shape) < 680000;
ALTER TABLE review.change_items ENABLE TRIGGER guard_change_items;

ALTER TABLE review.base_versions DISABLE TRIGGER guard_base_versions;
UPDATE review.base_versions
SET shape_snapshot = CASE WHEN public.ST_XMin(shape_snapshot) < 655000 THEN public.ST_Translate(shape_snapshot, 36000, 61200) ELSE public.ST_Translate(shape_snapshot, 25000, 51200) END
WHERE shape_snapshot IS NOT NULL AND public.ST_XMin(shape_snapshot) < 680000;
ALTER TABLE review.base_versions ENABLE TRIGGER guard_base_versions;

UPDATE imports.staged_features
SET source_shape = CASE WHEN public.ST_XMin(source_shape) < 655000 THEN public.ST_Translate(source_shape, 36000, 61200) ELSE public.ST_Translate(source_shape, 25000, 51200) END
WHERE source_shape IS NOT NULL AND public.ST_XMin(source_shape) < 680000;

UPDATE imports.staged_features
SET shape = CASE WHEN public.ST_XMin(shape) < 655000 THEN public.ST_Translate(shape, 36000, 61200) ELSE public.ST_Translate(shape, 25000, 51200) END
WHERE shape IS NOT NULL AND public.ST_XMin(shape) < 680000;

-- Enrich >= 56 of 59 columns across ALL parcels in gis.cp_parcel.
WITH ranked AS (
    SELECT
        p.feature_id,
        row_number() OVER (ORDER BY p."OBJECTID") AS rn,
        public.ST_Area(p."Shape") AS calc_area,
        public.ST_Perimeter(p."Shape") AS calc_perim,
        CASE
            WHEN p.landuse_type_id IS NOT NULL AND EXISTS (SELECT 1 FROM ref.primary_use pu WHERE pu.code = p.landuse_type_id)
                THEN p.landuse_type_id
            WHEN (row_number() OVER (ORDER BY p."OBJECTID")) % 10 IN (4, 8) THEN 12
            WHEN (row_number() OVER (ORDER BY p."OBJECTID")) % 10 = 9 THEN 5
            WHEN (row_number() OVER (ORDER BY p."OBJECTID")) % 5 = 0 THEN 41
            WHEN (row_number() OVER (ORDER BY p."OBJECTID")) % 3 = 0 THEN 3
            ELSE 1
        END AS effective_use,
        CASE
            WHEN p.status_id IS NOT NULL THEN p.status_id
            WHEN (row_number() OVER (ORDER BY p."OBJECTID")) % 5 = 0 THEN 4
            ELSE 1 + ((row_number() OVER (ORDER BY p."OBJECTID") - 1) % 3)
        END AS effective_status
    FROM gis.cp_parcel p
    WHERE p."Shape" IS NOT NULL
)
UPDATE gis.cp_parcel p
SET
    id = coalesce(p.id, 3000000 + r.rn::int),
    parcel_number = coalesce(nullif(btrim(p.parcel_number), ''), 'NAC-R7-' || lpad(r.rn::text, 3, '0')),
    landuse_type_id = r.effective_use,
    specific_landuse_id = coalesce(p.specific_landuse_id,
        CASE r.effective_use
            WHEN 12 THEN 1218
            WHEN 5 THEN 520
            WHEN 3 THEN 301
            WHEN 13 THEN 1301
            WHEN 2 THEN 201
            WHEN 4 THEN 401
            WHEN 6 THEN 601
            WHEN 41 THEN 100
            ELSE 105
        END),
    status_id = r.effective_status,
    district_id = 1 + ((r.rn::int - 1) % 5),
    district_name = CASE (r.rn::int - 1) % 5
        WHEN 0 THEN 'حي المال والأعمال — CBD'
        WHEN 1 THEN 'الحي الحكومي — Ministries'
        WHEN 2 THEN 'الحي السكني السابع — R7'
        WHEN 3 THEN 'الحي السكني الثامن — R8'
        ELSE 'محور بن زايد الشمالي — Bin Zayed'
    END,
    project_name = CASE
        WHEN r.effective_use IN (12, 5, 4, 6) THEN 'مجمع مرافق وخدمات العاصمة الإدارية — القطاع ' || (1 + (r.rn::int % 4))
        WHEN r.effective_status = 4 OR r.effective_use = 41 THEN 'طرح استثماري متاح — منطقة R' || (7 + (r.rn::int % 2)) || ' قطاع ' || chr(65 + (r.rn::int % 4))
        WHEN r.effective_use IN (3, 13) THEN 'برج ومجمع أعمال الحي المركزي CBD-' || lpad(r.rn::text, 2, '0')
        ELSE 'كمبوند ومشروع العاصمة الإدارية NAC-' || lpad(r.rn::text, 2, '0')
    END,
    developer_name = CASE (r.rn::int - 1) % 6
        WHEN 0 THEN 'شركة طلعت مصطفى القابضة — TMG'
        WHEN 1 THEN 'بالم هيلز للتعمير — Palm Hills'
        WHEN 2 THEN 'سيتي إيدج للتطوير العقاري — City Edge'
        WHEN 3 THEN 'إعمار مصر للتنمية — Emaar Misr'
        WHEN 4 THEN 'حسن علام العقارية — Hassan Allam'
        ELSE 'ماونتن فيو للتنمية — Mountain View'
    END,
    contractor_name = CASE (r.rn::int - 1) % 5
        WHEN 0 THEN 'أوراسكوم للإنشاءات — Orascom'
        WHEN 1 THEN 'المقاولون العرب — Arab Contractors'
        WHEN 2 THEN 'حسن علام للإنشاءات — HAC'
        WHEN 3 THEN 'ريدكون للتعمير — Redcon'
        ELSE 'رواد الهندسة الحديثة — Rowad'
    END,
    consultant_name = CASE (r.rn::int - 1) % 5
        WHEN 0 THEN 'دار الهندسة — Dar Al-Handasah'
        WHEN 1 THEN 'مكتب صبور للاستشارات — Sabbour'
        WHEN 2 THEN 'إيكوم للاستشارات — AECOM Egypt'
        WHEN 3 THEN 'شاكر للاستشارات الهندسية — Shaker'
        ELSE 'مجموعة ECG الهندسية — ECG'
    END,
    contact_email = 'gis.parcel' || r.rn::text || '@acud-nac.eg',
    contact_phone = '+20-2-2069' || lpad((1000 + r.rn::int)::text, 4, '0'),
    valid_from = coalesce(p.valid_from, timestamp '2024-01-15 09:00:00' + ((r.rn::int - 1) * interval '3 days')),
    valid_to = coalesce(p.valid_to, timestamp '2032-12-31 17:00:00'),
    allocationd_date = CASE
        WHEN r.effective_status = 4 THEN coalesce(p.allocationd_date, timestamp '2025-11-01 09:00:00')
        ELSE coalesce(p.allocationd_date, timestamp '2024-03-01 09:00:00' + ((r.rn::int - 1) * interval '7 days'))
    END,
    date_of_delivery = coalesce(p.date_of_delivery, timestamp '2024-06-15 09:00:00' + ((r.rn::int - 1) * interval '7 days')),
    license_status = CASE
        WHEN r.effective_status = 4 OR r.effective_use = 41 THEN 0::smallint
        WHEN r.rn % 5 = 0 THEN 2::smallint
        WHEN r.rn % 7 = 0 THEN 3::smallint
        ELSE 1::smallint
    END,
    license_date = coalesce(p.license_date, timestamp '2024-09-01 09:00:00' + ((r.rn::int - 1) * interval '5 days')),
    distinct_field = coalesce(p.distinct_field, (1 + (r.rn % 2))::smallint),
    statement_of_validity = coalesce(p.statement_of_validity, (CASE WHEN r.rn % 9 = 0 THEN 2 ELSE 1 END)::smallint),
    violation_status = coalesce(p.violation_status, (CASE WHEN r.rn % 11 = 0 THEN 1 ELSE 0 END)::smallint),
    violation_description = CASE
        WHEN coalesce(p.violation_status, (CASE WHEN r.rn % 11 = 0 THEN 1 ELSE 0 END)::smallint) > 0
            THEN 'ملاحظة ارتداد واجهة قيد التسوية الهندسية'
        ELSE 'لا توجد مخالفات بنائية — مطابق للاشتراطات'
    END,
    total_area = round(r.calc_area::numeric, 2)::double precision,
    net_area = round((r.calc_area * 0.82)::numeric, 2)::double precision,
    financial_area = round((r.calc_area * 0.90)::numeric, 2)::double precision,
    gross_area_feddan = round((r.calc_area / 4200.83)::numeric, 4)::double precision,
    net_area_feddan = round(((r.calc_area * 0.82) / 4200.83)::numeric, 4)::double precision,
    financial_area_feddan = round(((r.calc_area * 0.90) / 4200.83)::numeric, 4)::double precision,
    "Shape_Area" = round(r.calc_area::numeric, 2)::double precision,
    "Shape_Length" = round(r.calc_perim::numeric, 2)::double precision,
    "geom_Area" = round(r.calc_area::numeric, 2)::double precision,
    "geom_Length" = round(r.calc_perim::numeric, 2)::double precision,
    setback = round((CASE WHEN r.rn % 3 = 0 THEN 6.0 ELSE 4.5 END)::numeric, 2)::double precision,
    max_height = CASE WHEN r.effective_use IN (3, 13) THEN 120.0 WHEN r.effective_use = 12 THEN 12.0 ELSE 32.0 END,
    max_height_floors = CASE WHEN r.effective_use IN (3, 13) THEN 30 WHEN r.effective_use = 12 THEN 2 ELSE 8 END,
    density_of_people = CASE WHEN r.effective_use IN (1, 2) THEN 240 + (r.rn::int % 80) WHEN r.effective_use IN (3, 13) THEN 420 ELSE 90 END,
    parking_lot_capacity = round((r.calc_area / 18.0)::numeric, 0)::double precision,
    parking_lot_need = 'مستوفٍ لاشتراطات الجراجات — NAC Code ' || (10 + (r.rn::int % 20)),
    landuse_type_third_id = 1000 + (r.rn::int % 8),
    capmas_id = 'CAPMAS-NAC-22992-' || lpad(r.rn::text, 4, '0'),
    type_of_drawing_id = 1 + (r.rn::int % 3),
    source = 'ACUD Enterprise GIS — NAC Survey 2026',
    developer_id = 101 + ((r.rn::int - 1) % 6),
    code = 'ACUD-NAC-2026-' || lpad(r.rn::text, 4, '0'),
    cluster_id = 1 + (r.rn::int % 8),
    republic_ruling_id = 57,
    neighboring_id = 1 + (r.rn::int % 12),
    planning_sector_id = 1 + (r.rn::int % 4),
    phase_id = CASE WHEN r.rn <= 25 THEN 1 ELSE 2 END,
    data_provider = 'قطاع نظم المعلومات الجغرافية — ACUD GIS',
    last_data_provider = 'إدارة الرفع المساحي والتدقيق — NAC 2026',
    date_created = coalesce(p.date_created, timestamp '2024-01-10 08:30:00'),
    date_modified = clock_timestamp()::timestamp,
    "Receiving_entity" = 1 + (r.rn::int % 3),
    implementation_period = CASE WHEN r.effective_use IN (3, 13) THEN 48.0 ELSE 36.0 END,
    "ID_sheets" = coalesce(nullif(btrim(p."ID_sheets"), ''), 'NAC-REG-' || lpad(r.rn::text, 3, '0'))
FROM ranked r
WHERE p.feature_id = r.feature_id;

-- 6. Upgrade Executive Dashboard Summary & AI Assistant Portfolio Summary with live metrics and filters.
DROP FUNCTION IF EXISTS gis.dashboard_summary(uuid, text, uuid);

CREATE OR REPLACE FUNCTION gis.dashboard_summary(
    actor uuid,
    filter_category text DEFAULT NULL,
    filter_scope uuid DEFAULT NULL,
    filter_district text DEFAULT NULL,
    filter_landuse integer DEFAULT NULL
)
RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path = gis, catalog, auth, ref, review, operations, public, pg_temp AS $$
    WITH allowed_scopes AS MATERIALIZED (
        SELECT DISTINCT g.scope_id
        FROM auth.effective_grants g
        WHERE g.user_id = actor AND g.layer_id = 'cp_parcel' AND g.action = 'View'
          AND (filter_scope IS NULL OR g.scope_id = filter_scope)
    ),
    base_parcels AS MATERIALIZED (
        SELECT DISTINCT ON (p.feature_id)
            p.feature_id,
            p.layer_id,
            coalesce(nullif(p.parcel_number, ''), p."OBJECTID"::text) AS label,
            coalesce(nullif(btrim(p.district_name), ''), 'غير محدد') AS district,
            p.project_name AS project,
            p.developer_name AS developer,
            p.landuse_type_id,
            pu.label AS use_label,
            p.status_id,
            coalesce(p.license_status, 0)::int AS license_status,
            round(coalesce(nullif(p.total_area, 0), public.ST_Area(p."Shape"))::numeric, 2)::double precision AS area_sqm,
            p."Shape" AS shape,
            CASE
                WHEN p.landuse_type_id IN (4,5,6,7,8,9,10,11,12,13,16,18,19,20,21,22,23,29)
                     OR p.specific_landuse_id IN (1216,1217,1218,40001,40002)
                THEN 'utility'
                WHEN p.status_id = 4
                     OR p.landuse_type_id = 41
                     OR (p.status_id IS NULL AND p.allocationd_date IS NULL AND nullif(btrim(p.developer_name), '') IS NULL)
                THEN 'untransacted'
                ELSE 'transacted'
            END AS category
        FROM gis.cp_parcel p
        JOIN gis.feature_registry r USING (feature_id)
        JOIN auth.feature_scopes fs USING (feature_id)
        JOIN allowed_scopes a ON a.scope_id = fs.scope_id
        LEFT JOIN ref.primary_use pu ON pu.code = p.landuse_type_id
        WHERE NOT r.archived
        ORDER BY p.feature_id
    ),
    filtered_parcels AS MATERIALIZED (
        SELECT * FROM base_parcels
        WHERE (filter_category IS NULL OR category = filter_category)
          AND (filter_district IS NULL OR district = filter_district)
          AND (filter_landuse IS NULL OR coalesce(landuse_type_id, 999) = filter_landuse)
    ),
    totals AS (
        SELECT count(*)::int AS total_count,
               coalesce(sum(area_sqm), 0)::double precision AS total_area,
               round((coalesce(sum(area_sqm), 0) / 4200.83)::numeric, 2)::double precision AS total_feddan,
               count(*) FILTER (WHERE license_status IN (1, 3))::int AS licensed_count
        FROM filtered_parcels
    ),
    pending_reviews AS (
        SELECT count(*)::int AS cnt
        FROM review.change_requests r
        WHERE r.status = 'submitted'
          AND r.scope_id IN (SELECT scope_id FROM allowed_scopes)
    ),
    pending_removals AS (
        SELECT (
            (SELECT count(*) FROM operations.feature_removal_requests fr
             WHERE fr.status = 'pending' AND (fr.scope_id IS NULL OR fr.scope_id IN (SELECT scope_id FROM allowed_scopes)))
            +
            (SELECT count(*) FROM operations.removals rem
             JOIN review.change_requests rc USING (request_id)
             WHERE rem.decision IS NULL AND rem.archived_at IS NULL AND rc.scope_id IN (SELECT scope_id FROM allowed_scopes))
        )::int AS cnt
    ),
    category_rows AS (
        SELECT c.key,
               c.sort_order,
               count(fp.feature_id)::int AS cnt,
               coalesce(sum(fp.area_sqm), 0)::double precision AS area,
               CASE WHEN (SELECT total_count FROM totals) > 0
                    THEN round((count(fp.feature_id)::numeric * 100.0) / (SELECT total_count FROM totals), 1)::double precision
                    ELSE 0::double precision END AS pct
        FROM (VALUES ('transacted', 1), ('untransacted', 2), ('utility', 3)) AS c(key, sort_order)
        LEFT JOIN filtered_parcels fp ON fp.category = c.key
        GROUP BY c.key, c.sort_order
    ),
    district_rows AS (
        SELECT district,
               count(*) FILTER (WHERE category = 'transacted')::int AS transacted,
               count(*) FILTER (WHERE category = 'untransacted')::int AS untransacted,
               count(*) FILTER (WHERE category = 'utility')::int AS utility,
               count(*)::int AS total,
               coalesce(sum(area_sqm), 0)::double precision AS area
        FROM filtered_parcels
        GROUP BY district
        ORDER BY total DESC, district ASC
        LIMIT 12
    ),
    landuse_rows AS (
        SELECT coalesce(landuse_type_id, 999) AS code,
               coalesce(use_label, 'غير محدد') AS label,
               count(*)::int AS cnt,
               coalesce(sum(area_sqm), 0)::double precision AS area
        FROM filtered_parcels
        GROUP BY coalesce(landuse_type_id, 999), coalesce(use_label, 'غير محدد')
        ORDER BY cnt DESC, code ASC
        LIMIT 10
    ),
    license_rows AS (
        SELECT license_status AS status,
               CASE license_status
                   WHEN 1 THEN 'Licensed'
                   WHEN 2 THEN 'Pending Renewal / Review'
                   WHEN 3 THEN 'Renewed & Active'
                   ELSE 'Unlicensed / Reserve'
               END AS label_en,
               CASE license_status
                   WHEN 1 THEN 'تراخيص سارية'
                   WHEN 2 THEN 'قيد المراجعة الفنية'
                   WHEN 3 THEN 'مجددة وسارية'
                   ELSE 'غير مصدرة / احتياطي'
               END AS label_ar,
               count(*)::int AS cnt
        FROM filtered_parcels
        GROUP BY license_status
        ORDER BY cnt DESC, license_status ASC
    ),
    developer_rows AS (
        SELECT coalesce(nullif(btrim(developer), ''), 'غير مخصص') AS developer,
               count(*)::int AS cnt,
               coalesce(sum(area_sqm), 0)::double precision AS area
        FROM filtered_parcels
        WHERE category <> 'untransacted'
          AND nullif(btrim(developer), '') IS NOT NULL
        GROUP BY coalesce(nullif(btrim(developer), ''), 'غير مخصص')
        ORDER BY area DESC, cnt DESC
        LIMIT 8
    ),
    all_districts AS (
        SELECT DISTINCT district FROM base_parcels ORDER BY district ASC
    ),
    all_landuses AS (
        SELECT DISTINCT coalesce(landuse_type_id, 999) AS code, coalesce(use_label, 'غير محدد') AS label
        FROM base_parcels ORDER BY code ASC
    ),
    parcel_rows AS (
        SELECT feature_id, layer_id, label, district, project, developer, status_id, license_status,
               category, area_sqm, use_label,
               public.ST_AsGeoJSON(shape, 9)::jsonb AS geometry
        FROM filtered_parcels
        ORDER BY label ASC, feature_id ASC
        LIMIT 500
    )
    SELECT jsonb_build_object(
        'TotalParcels', (SELECT total_count FROM totals),
        'TotalAreaSqM', (SELECT total_area FROM totals),
        'TotalAreaFeddan', (SELECT total_feddan FROM totals),
        'PendingReviewCount', (SELECT cnt FROM pending_reviews),
        'PendingRemovalCount', (SELECT cnt FROM pending_removals),
        'LicensedCount', (SELECT licensed_count FROM totals),
        'LicensedPercent', CASE WHEN (SELECT total_count FROM totals) > 0
            THEN round(((SELECT licensed_count FROM totals)::numeric * 100.0) / (SELECT total_count FROM totals), 1)::double precision
            ELSE 0::double precision END,
        'Categories', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'Key', key, 'Count', cnt, 'AreaSqM', area, 'Percent', pct) ORDER BY sort_order) FROM category_rows), '[]'::jsonb),
        'ByDistrict', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'District', district, 'Transacted', transacted, 'Untransacted', untransacted,
            'Utility', utility, 'Total', total, 'AreaSqM', area)) FROM district_rows), '[]'::jsonb),
        'ByLandUse', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'Code', code, 'Label', label, 'Count', cnt, 'AreaSqM', area)) FROM landuse_rows), '[]'::jsonb),
        'ByLicenseStatus', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'Status', status, 'LabelEn', label_en, 'LabelAr', label_ar, 'Count', cnt)) FROM license_rows), '[]'::jsonb),
        'TopDevelopers', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'Developer', developer, 'Count', cnt, 'AreaSqM', area)) FROM developer_rows), '[]'::jsonb),
        'AllDistricts', coalesce((SELECT jsonb_agg(district ORDER BY district) FROM all_districts), '[]'::jsonb),
        'AllLandUses', coalesce((SELECT jsonb_agg(jsonb_build_object('Code', code, 'Label', label) ORDER BY code) FROM all_landuses), '[]'::jsonb),
        'Parcels', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'FeatureId', feature_id, 'LayerId', layer_id, 'Label', label, 'District', district,
            'Project', project, 'Developer', developer, 'StatusId', status_id, 'LicenseStatus', license_status,
            'Category', category, 'AreaSqM', area_sqm, 'UseLabel', use_label,
            'Geometry', geometry)) FROM parcel_rows), '[]'::jsonb)
    )::text;
$$;

REVOKE ALL ON FUNCTION gis.dashboard_summary(uuid, text, uuid, text, integer) FROM PUBLIC;

DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
        GRANT EXECUTE ON FUNCTION gis.dashboard_summary(uuid, text, uuid, text, integer) TO hayyiz_api;
    END IF;
END $$;
