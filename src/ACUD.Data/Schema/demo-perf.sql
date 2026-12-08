WITH candidates AS (
    SELECT n, 'perf-parcel-' || n AS fixture_key
    FROM generate_series(1, current_setting('hayyiz.perf_count')::integer) n
), missing AS (
    SELECT n, fixture_key FROM candidates
    WHERE NOT EXISTS (SELECT FROM demo.feature_keys k WHERE k.fixture_key=candidates.fixture_key)
), inserted AS (
    INSERT INTO gis.cp_parcel (id,parcel_number,district_name,project_name,"Shape")
    SELECT 1000000+n, 'PERF '||n, CASE WHEN n % 2=0 THEN 'Demo district B' ELSE 'Demo district A' END,
           'Performance fixture', ST_Multi(ST_MakeEnvelope(
               652000+((n-1)%200)*32, 752000+((n-1)/200)*32,
               652024+((n-1)%200)*32, 752024+((n-1)/200)*32, 22992))
    FROM missing RETURNING id,feature_id
), tracked AS (
    INSERT INTO demo.feature_keys (fixture_key,feature_id)
    SELECT fixture_key,feature_id FROM missing JOIN inserted ON id=1000000+n RETURNING feature_id
)
INSERT INTO auth.feature_scopes
SELECT inserted.feature_id,
       (CASE WHEN inserted.id%2=0 THEN 'a6100000-0000-4000-8000-000000000002'
             ELSE 'a6100000-0000-4000-8000-000000000001' END)::uuid
FROM inserted JOIN tracked USING (feature_id);
