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
        'cleanFeatureIds', coalesce((SELECT jsonb_agg(feature_id ORDER BY feature_id)
            FROM issues WHERE cardinality(gap_codes) = 0), '[]'::jsonb),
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
