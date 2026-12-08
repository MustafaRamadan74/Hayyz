CREATE OR REPLACE FUNCTION docs.can_open_feature_version(feature uuid, document uuid, source_version int, actor uuid)
RETURNS boolean LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
    SELECT operations.version_available(document, source_version)
       AND docs.feature_has_grant(feature, actor, 'View');
$$;

CREATE OR REPLACE FUNCTION gis.assign_feature_identity() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'UPDATE' THEN
        IF (NEW.feature_id, NEW.layer_id, NEW."OBJECTID")
            IS DISTINCT FROM (OLD.feature_id, OLD.layer_id, OLD."OBJECTID") THEN
            RAISE EXCEPTION 'Feature identity is immutable' USING ERRCODE = '23514';
        END IF;
        RETURN NEW;
    END IF;
    IF NEW.layer_id <> TG_ARGV[0] THEN
        RAISE EXCEPTION 'Feature identity is assigned by its physical layer' USING ERRCODE = '23514';
    END IF;
    IF NEW.feature_id IS NOT NULL THEN
        IF nullif(current_setting('hayyiz.seed_feature_id', true), '') = 'allow' THEN
            INSERT INTO gis.feature_registry (feature_id, layer_id, object_id)
            VALUES (NEW.feature_id, TG_ARGV[0], NEW."OBJECTID")
            ON CONFLICT (feature_id) DO NOTHING;
            RETURN NEW;
        END IF;
        RAISE EXCEPTION 'Feature identity is assigned by its physical layer' USING ERRCODE = '23514';
    END IF;
    INSERT INTO gis.feature_registry (layer_id, object_id) VALUES (TG_ARGV[0], NEW."OBJECTID")
    RETURNING feature_id INTO NEW.feature_id;
    RETURN NEW;
END $$;

UPDATE auth.users
SET "IsActive" = false
WHERE "UserName" IN ('clerk02', 'editor02', 'reviewer02', 'sysadmin02', 'planning02', 'board02')
  AND "IsActive" = true;

WITH active_grants(user_id, actions) AS (VALUES
    ('a6000000-0000-4000-8000-000000000001'::uuid, ARRAY['View','Export','UploadDocument','ReadSource','UseAssistant']),
    ('a6000000-0000-4000-8000-000000000003'::uuid, ARRAY['View','Export','ProposeEdit','ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000005'::uuid, ARRAY['View','Review','PublishLayer','ReadSource','UseAssistant','ManageLayout','PublishLayout']),
    ('a6000000-0000-4000-8000-000000000007'::uuid, ARRAY['View','ManageUsers','DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000009'::uuid, ARRAY['View','UploadPlanningSource','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-00000000000b'::uuid, ARRAY['View','Export','UseAssistant'])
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

CREATE TABLE IF NOT EXISTS operations.activity_notifications (
    notification_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    recipient_id uuid NOT NULL REFERENCES auth.users ("Id"),
    actor_id uuid REFERENCES auth.users ("Id"),
    actor_name text NOT NULL,
    action_type text NOT NULL,
    title_en text NOT NULL,
    title_ar text NOT NULL,
    target_path text,
    layer_id text,
    scope_id uuid,
    feature_id uuid,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    read_at timestamptz
);
CREATE INDEX IF NOT EXISTS activity_notifications_unread
    ON operations.activity_notifications (recipient_id, notification_id DESC)
    WHERE read_at IS NULL;

CREATE INDEX IF NOT EXISTS cp_parcel_parcel_number_idx ON gis.cp_parcel (parcel_number, feature_id);
CREATE INDEX IF NOT EXISTS cp_parcel_dashboard_idx ON gis.cp_parcel (status_id, landuse_type_id, specific_landuse_id);

CREATE OR REPLACE FUNCTION gis.dashboard_summary(actor uuid, filter_category text DEFAULT NULL, filter_scope uuid DEFAULT NULL)
RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path = gis, catalog, auth, ref, review, public, pg_temp AS $$
    WITH allowed_scopes AS MATERIALIZED (
        SELECT DISTINCT g.scope_id
        FROM auth.effective_grants g
        WHERE g.user_id = actor AND g.layer_id = 'cp_parcel' AND g.action = 'View'
          AND (filter_scope IS NULL OR g.scope_id = filter_scope)
    ),
    scoped_parcels AS MATERIALIZED (
        SELECT DISTINCT ON (p.feature_id)
            p.feature_id,
            p.layer_id,
            coalesce(nullif(p.parcel_number, ''), p."OBJECTID"::text) AS label,
            coalesce(nullif(btrim(p.district_name), ''), 'Unspecified') AS district,
            p.project_name AS project,
            p.landuse_type_id,
            pu.label AS use_label,
            round(coalesce(nullif(p.total_area, 0), ST_Area(p."Shape"))::numeric, 2)::double precision AS area_sqm,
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
    totals AS (
        SELECT count(*)::int AS total_count,
               coalesce(sum(area_sqm), 0)::double precision AS total_area
        FROM scoped_parcels
    ),
    category_rows AS (
        SELECT c.key,
               c.sort_order,
               count(sp.feature_id)::int AS cnt,
               coalesce(sum(sp.area_sqm), 0)::double precision AS area,
               CASE WHEN (SELECT total_count FROM totals) > 0
                    THEN round((count(sp.feature_id)::numeric * 100.0) / (SELECT total_count FROM totals), 1)::double precision
                    ELSE 0::double precision END AS pct
        FROM (VALUES ('transacted', 1), ('untransacted', 2), ('utility', 3)) AS c(key, sort_order)
        LEFT JOIN scoped_parcels sp ON sp.category = c.key
        GROUP BY c.key, c.sort_order
    ),
    district_rows AS (
        SELECT district,
               count(*) FILTER (WHERE category = 'transacted')::int AS transacted,
               count(*) FILTER (WHERE category = 'untransacted')::int AS untransacted,
               count(*) FILTER (WHERE category = 'utility')::int AS utility,
               count(*)::int AS total,
               coalesce(sum(area_sqm), 0)::double precision AS area
        FROM scoped_parcels
        WHERE filter_category IS NULL OR category = filter_category
        GROUP BY district
        ORDER BY total DESC, district ASC
        LIMIT 10
    ),
    landuse_rows AS (
        SELECT coalesce(landuse_type_id, 999) AS code,
               coalesce(use_label, 'Unspecified') AS label,
               count(*)::int AS cnt,
               coalesce(sum(area_sqm), 0)::double precision AS area
        FROM scoped_parcels
        WHERE filter_category IS NULL OR category = filter_category
        GROUP BY coalesce(landuse_type_id, 999), coalesce(use_label, 'Unspecified')
        ORDER BY cnt DESC, code ASC
        LIMIT 8
    ),
    parcel_rows AS (
        SELECT feature_id, layer_id, label, district, project, category, area_sqm, use_label,
               ST_AsGeoJSON(shape, 9)::jsonb AS geometry
        FROM scoped_parcels
        WHERE filter_category IS NULL OR category = filter_category
        ORDER BY label ASC, feature_id ASC
        LIMIT 500
    )
    SELECT jsonb_build_object(
        'TotalParcels', (SELECT total_count FROM totals),
        'TotalAreaSqM', (SELECT total_area FROM totals),
        'Categories', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'Key', key, 'Count', cnt, 'AreaSqM', area, 'Percent', pct) ORDER BY sort_order) FROM category_rows), '[]'::jsonb),
        'ByDistrict', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'District', district, 'Transacted', transacted, 'Untransacted', untransacted,
            'Utility', utility, 'Total', total, 'AreaSqM', area)) FROM district_rows), '[]'::jsonb),
        'ByLandUse', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'Code', code, 'Label', label, 'Count', cnt, 'AreaSqM', area)) FROM landuse_rows), '[]'::jsonb),
        'Parcels', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'FeatureId', feature_id, 'LayerId', layer_id, 'Label', label, 'District', district,
            'Project', project, 'Category', category, 'AreaSqM', area_sqm, 'UseLabel', use_label,
            'Geometry', geometry)) FROM parcel_rows), '[]'::jsonb)
    )::text;
$$;

CREATE OR REPLACE FUNCTION gis.assistant_portfolio_summary(actor uuid)
RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path = gis, catalog, auth, ref, review, public, pg_temp AS $$
    WITH allowed_scopes AS MATERIALIZED (
        SELECT DISTINCT g.scope_id
        FROM auth.effective_grants g
        WHERE g.user_id = actor AND g.layer_id = 'cp_parcel' AND g.action = 'View'
    ),
    scoped AS MATERIALIZED (
        SELECT DISTINCT ON (p.feature_id)
            p.feature_id,
            r.version,
            coalesce(nullif(p.parcel_number, ''), p."OBJECTID"::text) AS label,
            coalesce(nullif(btrim(p.district_name), ''), 'Unspecified') AS district,
            round(coalesce(nullif(p.total_area, 0), ST_Area(p."Shape"))::numeric, 2)::double precision AS area_sqm,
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
        WHERE NOT r.archived
        ORDER BY p.feature_id
    ),
    stats AS (
        SELECT count(*)::int AS total_count,
               coalesce(sum(area_sqm), 0)::double precision AS total_area,
               count(*) FILTER (WHERE category = 'transacted')::int AS transacted_count,
               coalesce(sum(area_sqm) FILTER (WHERE category = 'transacted'), 0)::double precision AS transacted_area,
               count(*) FILTER (WHERE category = 'untransacted')::int AS untransacted_count,
               coalesce(sum(area_sqm) FILTER (WHERE category = 'untransacted'), 0)::double precision AS untransacted_area,
               count(*) FILTER (WHERE category = 'utility')::int AS utility_count,
               coalesce(sum(area_sqm) FILTER (WHERE category = 'utility'), 0)::double precision AS utility_area
        FROM scoped
    ),
    reviews AS (
        SELECT count(*) FILTER (WHERE r.status = 'approved')::int AS approved_reviews,
               count(*) FILTER (WHERE r.status = 'submitted')::int AS pending_reviews
        FROM review.change_requests r
        WHERE r.scope_id IN (SELECT scope_id FROM allowed_scopes)
    ),
    districts AS (
        SELECT district,
               count(*)::int AS total,
               count(*) FILTER (WHERE category = 'transacted')::int AS transacted,
               coalesce(sum(area_sqm), 0)::double precision AS area
        FROM scoped
        GROUP BY district
        ORDER BY total DESC, district ASC
        LIMIT 5
    ),
    samples AS (
        SELECT feature_id, version, label, district, area_sqm, category
        FROM scoped
        ORDER BY label ASC, feature_id ASC
        LIMIT 6
    )
    SELECT jsonb_build_object(
        'totalCount', (SELECT total_count FROM stats),
        'totalArea', (SELECT total_area FROM stats),
        'transactedCount', (SELECT transacted_count FROM stats),
        'transactedArea', (SELECT transacted_area FROM stats),
        'untransactedCount', (SELECT untransacted_count FROM stats),
        'untransactedArea', (SELECT untransacted_area FROM stats),
        'utilityCount', (SELECT utility_count FROM stats),
        'utilityArea', (SELECT utility_area FROM stats),
        'approvedReviews', (SELECT approved_reviews FROM reviews),
        'pendingReviews', (SELECT pending_reviews FROM reviews),
        'districts', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'district', district, 'total', total, 'transacted', transacted, 'area', area)) FROM districts), '[]'::jsonb),
        'samples', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'featureId', feature_id, 'version', version, 'label', label, 'district', district,
            'areaSqM', area_sqm, 'category', category)) FROM samples), '[]'::jsonb)
    )::text;
$$;

REVOKE ALL ON FUNCTION gis.dashboard_summary(uuid, text, uuid) FROM PUBLIC;
REVOKE ALL ON FUNCTION gis.assistant_portfolio_summary(uuid) FROM PUBLIC;

DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
        GRANT SELECT, INSERT ON operations.activity_notifications TO hayyiz_api;
        GRANT UPDATE (read_at) ON operations.activity_notifications TO hayyiz_api;
        GRANT USAGE ON ALL SEQUENCES IN SCHEMA operations TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION gis.dashboard_summary(uuid, text, uuid) TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION gis.assistant_portfolio_summary(uuid) TO hayyiz_api;
    END IF;
END $$;
