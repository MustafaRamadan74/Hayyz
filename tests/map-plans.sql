VACUUM (ANALYZE) gis.cp_parcel;
ANALYZE gis.feature_registry;
ANALYZE auth.feature_scopes;

\echo search_before
EXPLAIN (ANALYZE, BUFFERS)
SELECT feature_id FROM gis.cp_parcel
WHERE strpos(catalog.search_key(parcel_number),'perf997')>0
   OR strpos(catalog.search_key(district_name),'perf997')>0
   OR strpos(catalog.search_key(project_name),'perf997')>0;

\echo search_after
EXPLAIN (ANALYZE, BUFFERS)
SELECT feature_id FROM gis.cp_parcel
WHERE (catalog.search_key(parcel_number) || '|' || catalog.search_key(district_name) || '|' ||
       catalog.search_key(project_name)) LIKE '%perf997%';

\echo bbox_before
EXPLAIN (ANALYZE, BUFFERS)
SELECT f.feature_id, ST_AsGeoJSON(f.shape,17)
FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
WHERE f.layer_id='cp_parcel' AND NOT r.archived
AND f.shape && ST_MakeEnvelope(652000,752000,654750,752700,22992)
AND ST_Intersects(f.shape,ST_MakeEnvelope(652000,752000,654750,752700,22992))
AND docs.feature_has_grant(f.feature_id,'a6000000-0000-4000-8000-000000000001','View')
ORDER BY f.feature_id LIMIT 500;

\echo bbox_after
EXPLAIN (ANALYZE, BUFFERS)
WITH allowed AS MATERIALIZED (
    SELECT scope_id FROM auth.effective_grants WHERE user_id='a6000000-0000-4000-8000-000000000001'
        AND layer_id='cp_parcel' AND action='View'
)
SELECT f.feature_id, ST_AsGeoJSON(f.shape,17)
FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
WHERE f.layer_id='cp_parcel' AND NOT r.archived
AND f.shape && ST_MakeEnvelope(652000,752000,654750,752700,22992)
AND ST_Intersects(f.shape,ST_MakeEnvelope(652000,752000,654750,752700,22992))
AND EXISTS (SELECT FROM auth.feature_scopes s JOIN allowed a USING (scope_id) WHERE s.feature_id=f.feature_id)
ORDER BY f.feature_id LIMIT 500;

\echo mvt
EXPLAIN (ANALYZE, BUFFERS)
WITH encoded AS MATERIALIZED (
    SELECT f.feature_id::text AS feature_id,
        ST_AsMVTGeom(f.shape,ST_MakeEnvelope(652288,752128,652800,752640,22992)::box2d,4096,64,true) AS geom
    FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
    WHERE f.layer_id='cp_parcel' AND NOT r.archived
      AND f.shape && ST_MakeEnvelope(652280,752120,652808,752648,22992)
      AND EXISTS (SELECT FROM auth.feature_scopes s WHERE s.feature_id=f.feature_id
        AND s.scope_id='a6100000-0000-4000-8000-000000000001')
    ORDER BY f.feature_id LIMIT 15000
)
SELECT ST_AsMVT(encoded,'features',4096,'geom') FROM encoded WHERE geom IS NOT NULL;

\echo serving_indexes
SELECT schemaname,tablename,indexname FROM pg_indexes WHERE
    (schemaname='gis' AND tablename='cp_parcel') OR
    (schemaname='docs' AND tablename IN ('feature_documents','document_versions')) OR
    (schemaname='records' AND tablename='feature_sheet_rows') OR
    (schemaname='chat' AND tablename IN ('messages','message_documents'))
ORDER BY schemaname,tablename,indexname;
