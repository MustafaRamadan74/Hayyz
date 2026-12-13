ALTER TABLE operations.feature_removal_requests
    ADD COLUMN restored_at timestamptz,
    ADD COLUMN restored_by uuid REFERENCES auth.users ("Id"),
    ADD COLUMN restore_reason text;

CREATE FUNCTION operations.restore_direct_removal(proposal uuid, actor uuid, explanation text)
RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
DECLARE
    request operations.feature_removal_requests%ROWTYPE;
BEGIN
    SELECT * INTO request FROM operations.feature_removal_requests WHERE removal_id=proposal FOR UPDATE;
    IF NOT FOUND OR request.status<>'approved' OR request.restored_at IS NOT NULL
       OR nullif(btrim(explanation),'') IS NULL
       OR NOT EXISTS (
            SELECT FROM auth.effective_grants g WHERE g.user_id=actor AND g.layer_id=request.layer_id
                AND (request.scope_id IS NULL OR g.scope_id=request.scope_id) AND g.action='DecideRemoval'
       ) THEN RETURN false; END IF;

    PERFORM f.feature_id FROM gis.feature_registry f WHERE f.feature_id=request.feature_id
        AND f.archived AND f.version=request.base_version+1 FOR UPDATE;
    IF NOT FOUND OR EXISTS (
        SELECT FROM catalog.feature_read original
        JOIN catalog.feature_read other ON other.layer_id=original.layer_id AND other.feature_id<>original.feature_id
        JOIN gis.feature_registry active ON active.feature_id=other.feature_id AND NOT active.archived
        WHERE original.feature_id=request.feature_id AND ST_Intersects(other.shape, original.shape)
            AND ST_Area(ST_Intersection(other.shape,original.shape))>0.000001
    ) THEN RETURN false; END IF;

    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    UPDATE gis.feature_registry SET archived=false,version=version+1 WHERE feature_id=request.feature_id;
    UPDATE operations.feature_removal_requests SET restored_at=clock_timestamp(),restored_by=actor,
        restore_reason=btrim(explanation) WHERE removal_id=proposal;
    RETURN true;
END;
$$;
REVOKE ALL ON FUNCTION operations.restore_direct_removal(uuid,uuid,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION operations.restore_direct_removal(uuid,uuid,text) TO hayyiz_api;
CREATE FUNCTION operations.archived_parcels(actor uuid, include_restored boolean)
RETURNS TABLE(request_id uuid,feature_id uuid,parcel_code text,district text,area_sqm double precision,
    archived_at timestamptz,reason text,restored_at timestamptz,restore_reason text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
    SELECT archive.request_id AS "RequestId", parcel.feature_id AS "FeatureId",
        coalesce(nullif(parcel.parcel_number,''),parcel."OBJECTID"::text) AS "ParcelCode",
        parcel.district_name AS "District", coalesce(parcel.total_area,public.ST_Area(parcel."Shape"))::double precision AS "AreaSqM",
        archive.archived_at AS "ArchivedAt", archive.reason AS "Reason",
        archive.restored_at AS "RestoredAt", archive.restore_reason AS "RestoreReason"
    FROM (
        SELECT r.request_id, a.feature_id, r.archived_at,
            coalesce(r.decision_reason, r.technical_reason, '') AS reason, r.restored_at, r.restore_reason
        FROM operations.removals r JOIN operations.archive_entries a USING (request_id)
        WHERE a.entity_kind='Feature' AND r.archived_at IS NOT NULL
            AND operations.can_administer_removal(r.request_id,actor)
        UNION ALL
        SELECT fr.removal_id,fr.feature_id,fr.decided_at,fr.reason,fr.restored_at,fr.restore_reason
        FROM operations.feature_removal_requests fr
        WHERE fr.status='approved' AND EXISTS (
            SELECT FROM auth.effective_grants g WHERE g.user_id=actor AND g.layer_id=fr.layer_id
              AND (fr.scope_id IS NULL OR fr.scope_id=g.scope_id) AND g.action='DecideRemoval'
        )
    ) archive JOIN gis.cp_parcel parcel USING (feature_id)
    JOIN gis.feature_registry registry USING (feature_id)
    WHERE (archive.restored_at IS NOT NULL)=include_restored AND (include_restored OR registry.archived)
    ORDER BY archive.archived_at DESC,parcel.parcel_number,archive.request_id
$$;
REVOKE ALL ON FUNCTION operations.archived_parcels(uuid,boolean) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION operations.archived_parcels(uuid,boolean) TO hayyiz_api;

CREATE TABLE operations.assistant_layout_selections (
    selection_id uuid PRIMARY KEY,
    actor_id uuid NOT NULL REFERENCES auth.users ("Id") ON DELETE CASCADE,
    feature_ids uuid[] NOT NULL CHECK (cardinality(feature_ids)>0),
    title text NOT NULL
);
GRANT SELECT, INSERT ON operations.assistant_layout_selections TO hayyiz_api;

UPDATE docs.document_text_jobs SET status='pending',available_at=clock_timestamp(),lease=NULL
WHERE status IN ('unreadable','failed');

CREATE OR REPLACE FUNCTION gis.assistant_search_parcels(
    actor uuid,
    p_query text DEFAULT NULL,
    p_district text DEFAULT NULL,
    p_developer text DEFAULT NULL,
    p_landuse text DEFAULT NULL,
    p_min_area_m2 double precision DEFAULT NULL,
    p_max_area_m2 double precision DEFAULT NULL,
    p_min_area_feddan double precision DEFAULT NULL,
    p_max_area_feddan double precision DEFAULT NULL,
    p_license_status text DEFAULT NULL,
    p_is_all_parcels boolean DEFAULT false,
    p_limit integer DEFAULT 50
)
RETURNS text
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = gis, catalog, auth, ref, review, docs, operations, public, pg_temp
AS $$
    WITH params AS (
        SELECT
            catalog.normalize_ar(p_query) AS q_norm,
            NULLIF(btrim(p_query), '') AS q_raw,
            NULLIF((SELECT catalog.normalize_ar(a.canonical_value) FROM catalog.entity_aliases a
                    WHERE a.alias_normalized = catalog.normalize_ar(p_query) LIMIT 1), '') AS q_alias_norm,
            NULLIF(catalog.normalize_ar(catalog.resolve_alias('district', p_district)), '') AS dist_canon,
            NULLIF(catalog.normalize_ar(catalog.resolve_alias('developer', p_developer)), '') AS dev_canon,
            NULLIF(catalog.normalize_ar(catalog.resolve_alias('landuse', p_landuse)), '') AS lu_canon,
            coalesce(p_min_area_m2, p_min_area_feddan * 4200.8335) AS eff_min_m2,
            coalesce(p_max_area_m2, p_max_area_feddan * 4200.8335) AS eff_max_m2,
            NULLIF(catalog.normalize_ar(p_license_status), '') AS lic_norm
    ),
    base AS (
        SELECT
            p.feature_id,
            r.version,
            coalesce(nullif(btrim(p.parcel_number), ''), p."OBJECTID"::text) AS parcel_number,
            coalesce(nullif(btrim(p.district_name), ''), 'غير محدد') AS district_name,
            p.project_name,
            p.developer_name,
            p.landuse_type_id,
            hs.landuse_label,
            hs.category,
            hs.score AS health_score,
            hs.color_band,
            hs.license_status,
            hs.violation_status,
            hs.docs_count,
            hs.area_sqm,
            hs.area_feddan,
            ARRAY[
                round(public.ST_XMin(p."Shape")::numeric, 2)::double precision,
                round(public.ST_YMin(p."Shape")::numeric, 2)::double precision,
                round(public.ST_XMax(p."Shape")::numeric, 2)::double precision,
                round(public.ST_YMax(p."Shape")::numeric, 2)::double precision
            ] AS extent,
            catalog.normalize_ar(p.parcel_number) AS norm_code,
            catalog.normalize_ar(p.district_name) AS norm_dist,
            catalog.normalize_ar(p.developer_name) AS norm_dev,
            catalog.normalize_ar(p.project_name) AS norm_proj,
            catalog.normalize_ar(hs.landuse_label) AS norm_lu
        FROM gis.parcel_health_scores(actor) hs
        JOIN gis.cp_parcel p USING (feature_id)
        JOIN gis.feature_registry r USING (feature_id)
        WHERE NOT r.archived
    ),
    candidates AS (
        SELECT b.*,
               CASE
                   WHEN b.feature_id::text = prm.q_raw THEN 101.0
                   WHEN prm.q_norm <> '' AND b.norm_code = prm.q_norm THEN 100.0
                   WHEN prm.q_norm <> '' AND b.norm_code LIKE prm.q_norm || '%' THEN 90.0
                   WHEN prm.q_norm <> '' THEN greatest(
                       similarity(b.norm_code, prm.q_norm),
                       similarity(b.norm_dist, prm.q_norm),
                       similarity(b.norm_dev, prm.q_norm),
                       similarity(b.norm_proj, prm.q_norm)
                   )
                   ELSE 1.0
               END AS rank_score
        FROM base b
        CROSS JOIN params prm
        WHERE (
            p_is_all_parcels
            OR (prm.q_norm = '' OR (
                b.feature_id::text = prm.q_raw
                OR b.norm_code = prm.q_norm
                OR b.norm_code LIKE '%' || prm.q_norm || '%'
                OR b.norm_dist LIKE '%' || prm.q_norm || '%'
                OR b.norm_dev LIKE '%' || prm.q_norm || '%'
                OR b.norm_proj LIKE '%' || prm.q_norm || '%'
                OR b.norm_lu LIKE '%' || prm.q_norm || '%'
                OR b.norm_code % prm.q_norm
                OR b.norm_dev % prm.q_norm
                OR (prm.q_alias_norm IS NOT NULL AND (
                    b.norm_dist LIKE '%' || prm.q_alias_norm || '%'
                    OR b.norm_dev LIKE '%' || prm.q_alias_norm || '%'
                    OR b.norm_lu LIKE '%' || prm.q_alias_norm || '%'
                ))
            ))
        )
          AND (prm.dist_canon IS NULL OR b.norm_dist LIKE '%' || prm.dist_canon || '%')
          AND (prm.dev_canon IS NULL OR b.norm_dev LIKE '%' || prm.dev_canon || '%')
          AND (prm.lu_canon IS NULL OR b.norm_lu LIKE '%' || prm.lu_canon || '%')
          AND (prm.eff_min_m2 IS NULL OR b.area_sqm >= prm.eff_min_m2)
          AND (prm.eff_max_m2 IS NULL OR b.area_sqm <= prm.eff_max_m2)
          AND (prm.lic_norm IS NULL OR (
              CASE
                  WHEN prm.lic_norm IN ('1', 'licensed', 'مرخص', 'مرخصه', 'ساري', 'ساريه') THEN b.license_status IN (1, 3)
                  WHEN prm.lic_norm IN ('2', 'pending', 'قيد المراجعه', 'معلق') THEN b.license_status = 2
                  WHEN prm.lic_norm IN ('0', 'unlicensed', 'غير مرخص', 'غير مرخصه', 'بدون ترخيص') THEN b.license_status NOT IN (1, 3)
                  ELSE true
              END
          ))
    ),
    matched AS (
        SELECT c.* FROM candidates c
        WHERE p_is_all_parcels
           OR c.rank_score >= 100.0
           OR NOT EXISTS (SELECT 1 FROM candidates exact WHERE exact.rank_score >= 100.0)
    ),
    totals AS (
        SELECT count(*)::int AS total_matches,
               coalesce(round(sum(area_sqm)::numeric, 2), 0)::double precision AS total_area_m2,
               coalesce(round((sum(area_sqm) / 4200.8335)::numeric, 4), 0)::double precision AS total_area_feddan
        FROM matched
    ),
    limited AS (
        SELECT * FROM matched
        ORDER BY rank_score DESC, length(parcel_number) ASC, parcel_number ASC
        LIMIT greatest(1, least(coalesce(p_limit, 50), 200))
    )
    SELECT jsonb_build_object(
        'featureIds', coalesce((SELECT jsonb_agg(feature_id ORDER BY feature_id) FROM matched), '[]'::jsonb),
        'totalMatches', (SELECT total_matches FROM totals),
        'totalAreaSqM', (SELECT total_area_m2 FROM totals),
        'totalAreaFeddan', (SELECT total_area_feddan FROM totals),
        'feddanFactor', 4200.8335,
        'items', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'featureId', feature_id,
            'version', version,
            'parcelNumber', parcel_number,
            'district', district_name,
            'project', project_name,
            'developer', developer_name,
            'landUse', landuse_label,
            'category', category,
            'healthScore', health_score,
            'colorBand', color_band,
            'licenseStatus', license_status,
            'violationStatus', violation_status,
            'docsCount', docs_count,
            'areaSqM', area_sqm,
            'areaFeddan', area_feddan,
            'extent', extent
        )) FROM limited), '[]'::jsonb)
    )::text;
$$;

CREATE OR REPLACE FUNCTION gis.assistant_data_quality_audit(
    actor uuid,
    p_district text DEFAULT NULL,
    p_category text DEFAULT NULL,
    p_threshold_days integer DEFAULT 7
)
RETURNS text
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = gis, catalog, auth, ref, docs, operations, public, pg_temp
AS $$
    WITH prm AS (
        SELECT
            NULLIF(catalog.normalize_ar(catalog.resolve_alias('district', p_district)), '') AS dist_canon,
            NULLIF(btrim(p_category), '') AS cat_filter,
            greatest(1, coalesce(p_threshold_days, 7)) AS overdue_days
    ),
    scoped AS (
        SELECT
            hs.feature_id,
            hs.parcel_number,
            hs.district_name,
            hs.developer_name,
            hs.category,
            hs.score AS health_score,
            hs.color_band,
            hs.docs_count,
            hs.license_status,
            hs.violation_status,
            hs.area_sqm,
            p.landuse_type_id,
            public.ST_IsValid(p."Shape") AS geom_valid,
            (SELECT count(*)::int FROM operations.ticket_features tf
             JOIN operations.tasks t USING (ticket_id)
             WHERE tf.feature_id = hs.feature_id AND t.completed_at IS NULL
               AND t.created_at < (clock_timestamp() - (prm.overdue_days || ' days')::interval)) AS overdue_tasks
        FROM gis.parcel_health_scores(actor) hs
        JOIN gis.cp_parcel p USING (feature_id)
        CROSS JOIN prm
        WHERE (prm.dist_canon IS NULL OR catalog.normalize_ar(hs.district_name) LIKE '%' || prm.dist_canon || '%')
          AND (prm.cat_filter IS NULL OR hs.category = prm.cat_filter)
    ),
    issues AS (
        SELECT
            feature_id,
            parcel_number,
            district_name,
            category,
            health_score,
            color_band,
            area_sqm,
            overdue_tasks,
            ARRAY_REMOVE(ARRAY[
                CASE WHEN NOT geom_valid THEN 'invalid_geometry' END,
                CASE WHEN area_sqm <= 0 THEN 'zero_or_missing_area' END,
                CASE WHEN landuse_type_id IS NULL THEN 'missing_landuse' END,
                CASE WHEN district_name = 'غير محدد' THEN 'missing_district' END,
                -- Transacted-only rules: never trigger false alerts on untransacted reserve land!
                CASE WHEN category = 'transacted' AND developer_name IS NULL THEN 'transacted_missing_developer' END,
                CASE WHEN category = 'transacted' AND license_status NOT IN (1, 3) THEN 'transacted_unlicensed_or_delayed' END,
                CASE WHEN category = 'transacted' AND docs_count = 0 THEN 'transacted_missing_documents' END,
                CASE WHEN overdue_tasks > 0 THEN 'overdue_tasks' END
            ], NULL) AS gap_codes
        FROM scoped
    ),
    flagged AS (
        SELECT * FROM issues WHERE cardinality(gap_codes) > 0
        ORDER BY cardinality(gap_codes) DESC, health_score ASC, parcel_number ASC
    )
    SELECT jsonb_build_object(
        'auditedCount', (SELECT count(*)::int FROM scoped),
        'featureIds', coalesce((SELECT jsonb_agg(feature_id ORDER BY feature_id) FROM flagged), '[]'::jsonb),
        'flaggedCount', (SELECT count(*)::int FROM flagged),
        'cleanCount', (SELECT count(*)::int FROM issues WHERE cardinality(gap_codes) = 0),
        'thresholdDays', (SELECT overdue_days FROM prm),
        'gapCounts', jsonb_build_object(
            'invalidGeometry', (SELECT count(*)::int FROM scoped WHERE NOT geom_valid),
            'transactedMissingDeveloper', (SELECT count(*)::int FROM scoped WHERE category = 'transacted' AND developer_name IS NULL),
            'transactedUnlicensed', (SELECT count(*)::int FROM scoped WHERE category = 'transacted' AND license_status NOT IN (1, 3)),
            'transactedMissingDocs', (SELECT count(*)::int FROM scoped WHERE category = 'transacted' AND docs_count = 0),
            'overdueTasks', (SELECT count(*)::int FROM scoped WHERE overdue_tasks > 0)
        ),
        'items', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'featureId', feature_id,
            'parcelNumber', parcel_number,
            'district', district_name,
            'category', category,
            'healthScore', health_score,
            'colorBand', color_band,
            'areaSqM', area_sqm,
            'overdueTasks', overdue_tasks,
            'gapCodes', gap_codes,
            'fixPath', '/workspace/office?feature=' || feature_id::text
        )) FROM (SELECT * FROM flagged LIMIT 100) f), '[]'::jsonb)
    )::text;
$$;
