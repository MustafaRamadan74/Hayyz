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
