-- ACUD Round 3: Guarantee newly created/approved parcels receive scope & searchable NAC defaults,
-- backfill any existing newly created parcels missing scope or label/area defaults, and bump map revision.

INSERT INTO auth.feature_scopes (feature_id, scope_id)
SELECT pc.feature_id, r.scope_id
FROM review.published_creations pc
JOIN review.change_items i USING (item_id)
JOIN review.change_requests r USING (request_id)
WHERE r.status = 'approved'
ON CONFLICT DO NOTHING;

UPDATE gis.cp_parcel p
SET parcel_number = COALESCE(NULLIF(btrim(p.parcel_number), ''), 'NAC-NEW-' || p."OBJECTID"::text),
    district_name = COALESCE(NULLIF(btrim(p.district_name), ''), 'New Administrative Capital'),
    total_area = COALESCE(p.total_area, ROUND(public.ST_Area(p."Shape")::numeric, 2)),
    gross_area_feddan = COALESCE(p.gross_area_feddan, ROUND((public.ST_Area(p."Shape") / 4200.83)::numeric, 4))
FROM review.published_creations pc
WHERE pc.feature_id = p.feature_id
  AND (
    NULLIF(btrim(p.parcel_number), '') IS NULL
    OR NULLIF(btrim(p.district_name), '') IS NULL
    OR p.total_area IS NULL
    OR p.gross_area_feddan IS NULL
  );

CREATE OR REPLACE FUNCTION review.apply_feature_changes(target uuid, actor uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    item record;
    values_to_write jsonb;
    columns text;
    assignments text;
    target_feature uuid;
    username text;
BEGIN
    IF review.lock_publication(target, actor) <> 'ready' THEN RETURN; END IF;
    IF NOT review.request_access(target, actor, 'Review') THEN
        RAISE EXCEPTION 'Missing scoped review permission' USING ERRCODE = '42501';
    END IF;
    IF EXISTS (
        SELECT FROM review.change_items i
        JOIN review.change_requests r USING (request_id)
        LEFT JOIN review.base_versions b USING (item_id)
        WHERE i.request_id = target AND (
            (b.sheet_row_ids IS NOT NULL AND b.sheet_row_ids <> review.feature_sheet_ids(i.feature_id))
            OR NOT review.can_link_sheets(i.layer_id, r.scope_id, i.proposed_sheet_row_ids)
        )
    ) THEN
        RAISE EXCEPTION 'Sheet links changed after submission' USING ERRCODE = '40001';
    END IF;
    SELECT "UserName" INTO STRICT username FROM auth.users WHERE "Id" = actor;

    FOR item IN
        SELECT i.*, l.table_name, r.scope_id FROM review.change_items i
        JOIN catalog.layers l USING (layer_id) JOIN review.change_requests r USING (request_id)
        WHERE i.request_id = target ORDER BY i.feature_id NULLS LAST, i.item_id
    LOOP
        IF item.operation = 'archive' THEN CONTINUE; END IF;
        IF item.operation NOT IN ('create', 'update') THEN
            RAISE EXCEPTION 'Unsupported publication operation' USING ERRCODE = '22023';
        END IF;

        target_feature := item.feature_id;
        values_to_write := review.validate_attributes(item.layer_id, item.proposed_values)
                           || coalesce(review.geometry_measures(item.layer_id, item.proposed_shape), '{}'::jsonb);
        SELECT string_agg(format('%I', key), ', ' ORDER BY key),
               string_agg(format('%1$I=patch.%1$I', key), ', ' ORDER BY key)
        INTO columns, assignments FROM jsonb_object_keys(values_to_write) AS patch(key);

        IF item.operation = 'create' THEN
            IF item.proposed_shape IS NULL THEN
                RAISE EXCEPTION 'A new feature needs geometry' USING ERRCODE = '22023';
            END IF;
            IF columns IS NULL THEN
                EXECUTE format('INSERT INTO gis.%I ("Shape") VALUES ($1) RETURNING feature_id', item.table_name)
                INTO target_feature USING item.proposed_shape;
            ELSE
                EXECUTE format('INSERT INTO gis.%1$I ("Shape", %2$s)
                    SELECT $1, %2$s FROM jsonb_populate_record(NULL::gis.%1$I, $2) RETURNING feature_id',
                    item.table_name, columns)
                INTO target_feature USING item.proposed_shape, values_to_write;
            END IF;

            IF item.table_name = 'cp_parcel' THEN
                UPDATE gis.cp_parcel
                SET parcel_number = COALESCE(NULLIF(btrim(parcel_number), ''), 'NAC-NEW-' || "OBJECTID"::text),
                    district_name = COALESCE(NULLIF(btrim(district_name), ''), 'New Administrative Capital'),
                    total_area = COALESCE(total_area, ROUND(public.ST_Area("Shape")::numeric, 2)),
                    gross_area_feddan = COALESCE(gross_area_feddan, ROUND((public.ST_Area("Shape") / 4200.83)::numeric, 4))
                WHERE feature_id = target_feature;
            END IF;

            INSERT INTO auth.feature_scopes (feature_id, scope_id)
            VALUES (target_feature, item.scope_id)
            ON CONFLICT DO NOTHING;

            INSERT INTO review.published_creations (item_id, feature_id)
            VALUES (item.item_id, target_feature)
            ON CONFLICT DO NOTHING;
        ELSIF columns IS NOT NULL OR item.proposed_shape IS NOT NULL THEN
            EXECUTE format('UPDATE gis.%1$I f SET %2$s
                FROM jsonb_populate_record(NULL::gis.%1$I, $1) patch WHERE f.feature_id = $3',
                item.table_name, concat_ws(', ', assignments,
                    CASE WHEN item.proposed_shape IS NOT NULL THEN '"Shape"=$2' END))
            USING values_to_write, item.proposed_shape, target_feature;

            IF item.table_name = 'cp_parcel' AND item.proposed_shape IS NOT NULL THEN
                UPDATE gis.cp_parcel
                SET total_area = ROUND(public.ST_Area("Shape")::numeric, 2),
                    gross_area_feddan = ROUND((public.ST_Area("Shape") / 4200.83)::numeric, 4)
                WHERE feature_id = target_feature
                  AND NOT (values_to_write ? 'total_area');
            END IF;
        END IF;

        IF item.proposed_sheet_row_ids IS NOT NULL THEN
            DELETE FROM records.feature_sheet_rows f WHERE f.feature_id = target_feature
                AND NOT (f.sheet_row_id = ANY(item.proposed_sheet_row_ids));
            INSERT INTO records.feature_sheet_rows (sheet_row_id, layer_id, feature_id, confirmed_by, confirmed_by_user_id)
                SELECT row_id, item.layer_id, target_feature, coalesce(username, actor::text), actor
                FROM unnest(item.proposed_sheet_row_ids) AS selected(row_id)
                ON CONFLICT (sheet_row_id, feature_id) DO NOTHING;
        END IF;
    END LOOP;

    UPDATE catalog.map_revision SET revision = revision + 1 WHERE singleton;
END $$;

REVOKE ALL ON FUNCTION review.apply_feature_changes(uuid, uuid) FROM PUBLIC;

-- Allow Reshape to accept either boundary-snapped endpoints OR any simple line crossing
-- a parcel exterior ring cleanly at two boundary intersections (auto-trimmed to the cut).
CREATE OR REPLACE FUNCTION spatial.reshape(
    shape public.geometry,
    sketch public.geometry,
    part integer,
    direction text,
    tolerance double precision)
RETURNS TABLE(proposed public.geometry, snaps jsonb)
LANGUAGE plpgsql
IMMUTABLE STRICT
AS $$
DECLARE
    boundary public.geometry := public.ST_ExteriorRing(public.ST_GeometryN(shape, part + 1));
    from_point public.geometry := public.ST_StartPoint(sketch);
    to_point public.geometry := public.ST_EndPoint(sketch);
    edge_tol double precision := GREATEST(coalesce(tolerance, 0.001), 0.25);
    cross_pts public.geometry;
    t_first double precision;
    t_last double precision;
    a double precision;
    b double precision;
    snapped_from public.geometry;
    snapped_to public.geometry;
    retained public.geometry;
BEGIN
    IF boundary IS NULL OR NOT public.ST_IsSimple(sketch) THEN
        RAISE EXCEPTION 'Reshape needs a simple line with both endpoints within tolerance of the selected exterior ring.'
            USING ERRCODE = '22023';
    END IF;

    IF public.ST_DWithin(boundary, from_point, edge_tol) AND public.ST_DWithin(boundary, to_point, edge_tol) THEN
        a := public.ST_LineLocatePoint(boundary, from_point);
        b := public.ST_LineLocatePoint(boundary, to_point);
        snapped_from := public.ST_LineInterpolatePoint(boundary, a);
        snapped_to := public.ST_LineInterpolatePoint(boundary, b);
    ELSE
        cross_pts := public.ST_CollectionExtract(public.ST_Intersection(boundary, sketch), 1);
        IF cross_pts IS NULL OR public.ST_IsEmpty(cross_pts) OR public.ST_NumGeometries(cross_pts) < 2 THEN
            RAISE EXCEPTION 'Reshape needs a simple line with both endpoints within tolerance of the selected exterior ring or crossing the boundary at two points.'
                USING ERRCODE = '22023';
        END IF;

        SELECT MIN(public.ST_LineLocatePoint(sketch, pt)), MAX(public.ST_LineLocatePoint(sketch, pt))
        INTO t_first, t_last
        FROM public.ST_DumpPoints(cross_pts) AS d(path, pt);

        IF t_first IS NULL OR t_last IS NULL OR t_last <= t_first THEN
            RAISE EXCEPTION 'Reshape endpoints must anchor at different positions.' USING ERRCODE = '22023';
        END IF;

        sketch := public.ST_LineSubstring(sketch, t_first, t_last);
        from_point := public.ST_StartPoint(sketch);
        to_point := public.ST_EndPoint(sketch);
        a := public.ST_LineLocatePoint(boundary, from_point);
        b := public.ST_LineLocatePoint(boundary, to_point);
        snapped_from := public.ST_LineInterpolatePoint(boundary, a);
        snapped_to := public.ST_LineInterpolatePoint(boundary, b);
    END IF;

    IF public.ST_Equals(snapped_from, snapped_to) THEN
        RAISE EXCEPTION 'Reshape endpoints must anchor at different positions.' USING ERRCODE = '22023';
    END IF;

    sketch := public.ST_SetPoint(public.ST_SetPoint(sketch, 0, snapped_from), public.ST_NPoints(sketch) - 1, snapped_to);
    IF direction = 'forward' THEN
        retained := spatial.ring_arc(boundary, b, a);
    ELSE
        sketch := public.ST_Reverse(sketch);
        retained := spatial.ring_arc(boundary, a, b);
    END IF;

    proposed := spatial.replace_polygon_ring(shape, part, 0, public.ST_MakeLine(sketch, retained));
    snaps := jsonb_build_array(
        jsonb_build_object(
            'source', spatial.point_json(from_point),
            'target', spatial.point_json(snapped_from),
            'distanceMetres', public.ST_Distance(from_point, snapped_from),
            'toleranceMetres', tolerance,
            'mode', 'edge'),
        jsonb_build_object(
            'source', spatial.point_json(to_point),
            'target', spatial.point_json(snapped_to),
            'distanceMetres', public.ST_Distance(to_point, snapped_to),
            'toleranceMetres', tolerance,
            'mode', 'edge'));
    RETURN NEXT;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
        GRANT EXECUTE ON FUNCTION review.apply_feature_changes(uuid, uuid) TO hayyiz_api;
    END IF;
END $$;

UPDATE catalog.map_revision SET revision = revision + 1 WHERE singleton;
