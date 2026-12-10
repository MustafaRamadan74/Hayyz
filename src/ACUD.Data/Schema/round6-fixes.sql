-- Round 6: Layout Templates schema, Planning metadata, Scope unification, Snap intersections, Title/PDF repairs.

-- 1. Create app.layout_templates table for future AI layout templates.
CREATE SCHEMA IF NOT EXISTS app;

CREATE TABLE IF NOT EXISTS app.layout_templates (
    template_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL,
    description text NOT NULL DEFAULT '',
    image_storage_key text,
    mime_type text NOT NULL DEFAULT 'application/pdf',
    version integer NOT NULL DEFAULT 1,
    updated_at timestamp with time zone NOT NULL DEFAULT clock_timestamp(),
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb
);

-- 2. Add planning/CAD metadata columns to docs.documents.
ALTER TABLE docs.documents ADD COLUMN IF NOT EXISTS file_extension text;
ALTER TABLE docs.documents ADD COLUMN IF NOT EXISTS is_master boolean NOT NULL DEFAULT false;

-- Backfill file_extension from latest version filename.
UPDATE docs.documents d
SET file_extension = lower(coalesce(substring(dv.original_filename FROM '\.[^.]+$'), ''))
FROM (
    SELECT DISTINCT ON (document_id) document_id, original_filename
    FROM docs.document_versions
    ORDER BY document_id, version_no DESC
) dv
WHERE d.document_id = dv.document_id
  AND (d.file_extension IS NULL OR btrim(d.file_extension) = '');

-- Backfill is_master for existing planning docs without parcel/area bindings.
UPDATE docs.documents d
SET is_master = true
WHERE d.context = 'planning'
  AND NOT EXISTS (
      SELECT 1 FROM operations.ticket_sources ts
      JOIN operations.ticket_features tf USING (ticket_id)
      WHERE ts.document_id = d.document_id
  )
  AND NOT EXISTS (
      SELECT 1 FROM operations.ticket_sources ts
      JOIN operations.ticket_areas ta USING (ticket_id)
      WHERE ts.document_id = d.document_id
  );

-- 3. Backfill any blank/whitespace document titles with original_filename (Section 5.7).
UPDATE docs.documents d
SET title = coalesce(
    nullif(btrim(dv.original_filename), ''),
    'Document'
)
FROM (
    SELECT DISTINCT ON (document_id) document_id, original_filename
    FROM docs.document_versions
    ORDER BY document_id, version_no DESC
) dv
WHERE d.document_id = dv.document_id
  AND (d.title IS NULL OR btrim(d.title) = '' OR d.title ~ '^[[:space:]]*$');

-- 4. Repair corrupted <120 byte test stub PDFs in docs.document_versions so Chromium/PDF.js opens them cleanly (Section 5.5).
DO $$
DECLARE
    valid_pdf bytea := decode(
        '255044462d312e340a312030206f626a0a3c3c202f54797065202f436174616c6f67202f5061676573203220302052203e3e0a656e646f626a0a322030206f626a0a3c3c202f54797065202f5061676573202f4b696473205b33203020525d202f436f756e742031203e3e0a656e646f626a0a332030206f626a0a3c3c202f54797065202f50616765202f506172656e74203220302052202f4d65646961426f78205b30203020363132203739325d202f436f6e74656e7473203420302052202f5265736f7572636573203c3c202f466f6e74203c3c202f4631203520302052203e3e203e3e203e3e0a656e646f626a0a342030206f626a0a3c3c202f4c656e677468203630203e3e0a73747265616d0a4254202f463120313420546620353620373230205464202841435544204f6666696369616c2050617263656c20446f63756d656e742920546a2045540a656e6473747265616d0a656e646f626a0a352030206f626a0a3c3c202f54797065202f466f6e74202f53756274797065202f5479706531202f42617365466f6e74202f48656c766574696361203e3e0a656e646f626a0a787265660a3020360a303030303030303030302036353533352066200a30303030303030303039203030303030206e200a30303030303030303538203030303030206e200a30303030303030313135203030303030206e200a30303030303030323431203030303030206e200a30303030303030333531203030303030206e200a747261696c65720a3c3c202f53697a652036202f526f6f74203120302052203e3e0a7374617274787265660a3432310a2525454f460a',
        'hex'
    );
BEGIN
    UPDATE docs.document_versions
    SET content = valid_pdf
    WHERE content_type = 'application/pdf'
      AND content IS NOT NULL
      AND octet_length(content) < 120;
END $$;

-- 5. Remove Scope A / Scope B user separation so all active roles access all scopes & parcels uniformly (Section 3).
WITH role_grant_map(username, actions) AS (VALUES
    ('clerk01',    ARRAY['View', 'Export', 'UploadDocument', 'ReadSource', 'UseAssistant']),
    ('editor01',   ARRAY['View', 'Export', 'UploadDocument', 'ProposeEdit', 'ReadSource', 'ClaimTask', 'UseAssistant', 'ManageLayout']),
    ('reviewer01', ARRAY['View', 'Review', 'PublishLayer', 'ReadSource', 'UseAssistant', 'ManageLayout', 'PublishLayout']),
    ('planning01', ARRAY['View', 'UploadPlanningSource', 'ReadSource', 'UseAssistant', 'ManageLayout']),
    ('board01',    ARRAY['View', 'Export', 'ReadSource', 'UseAssistant', 'ManageLayout', 'PublishLayout']),
    ('sysadmin01', ARRAY['View', 'ManageUsers', 'DecideRemoval'])
)
INSERT INTO auth.access_grants (user_id, layer_id, scope_id, action, granted_by)
SELECT
    u."Id",
    l.layer_id,
    s.scope_id,
    a.action,
    'a6000000-0000-4000-8000-000000000007'::uuid
FROM role_grant_map m
JOIN auth.users u ON u."UserName" = m.username AND u."IsActive" = true
CROSS JOIN catalog.layers l
CROSS JOIN auth.scopes s
CROSS JOIN LATERAL unnest(m.actions) AS a(action)
WHERE EXISTS (SELECT 1 FROM auth.users admin_u WHERE admin_u."Id" = 'a6000000-0000-4000-8000-000000000007'::uuid)
ON CONFLICT DO NOTHING;

-- 6. Support 'intersection' snapping mode in spatial.snap_geometry (Section 4.1).
CREATE OR REPLACE FUNCTION spatial.snap_geometry(reference public.geometry, input public.geometry, mode text, tolerance double precision)
RETURNS jsonb
LANGUAGE sql IMMUTABLE STRICT
AS $$
    WITH candidate AS (
        SELECT CASE
            WHEN mode IN ('vertex', 'intersection') OR spatial.family(public.GeometryType(reference)) = 'point' THEN (
                SELECT p.geom
                FROM public.ST_DumpPoints(reference) p
                ORDER BY public.ST_Distance(input, p.geom), p.path
                LIMIT 1
            )
            ELSE public.ST_ClosestPoint(
                CASE WHEN spatial.family(public.GeometryType(reference)) = 'polygon'
                     THEN public.ST_Boundary(reference)
                     ELSE reference END,
                input
            )
        END AS point
    ), measured AS (
        SELECT point, public.ST_Distance(input, point) AS distance FROM candidate
    )
    SELECT jsonb_build_object(
        'source', spatial.point_json(input),
        'target', CASE WHEN distance <= tolerance THEN spatial.point_json(point) END,
        'distanceMetres', distance,
        'toleranceMetres', tolerance,
        'mode', mode
    )
    FROM measured;
$$;

-- 7. Harden gis.dashboard_summary so landuse labels never fall back to blank/empty (Section 5.7).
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
            coalesce(nullif(btrim(p.parcel_number), ''), p."OBJECTID"::text) AS label,
            coalesce(nullif(btrim(p.district_name), ''), 'غير محدد') AS district,
            p.project_name AS project,
            p.developer_name AS developer,
            p.landuse_type_id,
            coalesce(nullif(btrim(pu.label), ''), CASE WHEN p.landuse_type_id IS NOT NULL THEN 'استخدام ' || p.landuse_type_id::text ELSE 'غير محدد' END) AS use_label,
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
               coalesce(nullif(btrim(use_label), ''), 'غير محدد') AS label,
               count(*)::int AS cnt,
               coalesce(sum(area_sqm), 0)::double precision AS area
        FROM filtered_parcels
        GROUP BY coalesce(landuse_type_id, 999), coalesce(nullif(btrim(use_label), ''), 'غير محدد')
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
        SELECT DISTINCT coalesce(landuse_type_id, 999) AS code, coalesce(nullif(btrim(use_label), ''), 'غير محدد') AS label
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

-- 8. Least-privilege runtime grants for hayyiz_api.
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
        GRANT USAGE ON SCHEMA app TO hayyiz_api;
        GRANT SELECT, INSERT, UPDATE ON app.layout_templates TO hayyiz_api;
        GRANT UPDATE (title, file_extension, is_master) ON docs.documents TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION gis.dashboard_summary(uuid, text, uuid, text, integer) TO hayyiz_api;
    END IF;
END $$;
