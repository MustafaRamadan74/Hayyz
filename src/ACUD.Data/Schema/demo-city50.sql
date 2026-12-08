SELECT demo.ensure_city_domain();

INSERT INTO auth.scopes VALUES
    ('a6100000-0000-4000-8000-000000000001','A','Demo scope A'),
    ('a6100000-0000-4000-8000-000000000002','B','Demo scope B')
ON CONFLICT (scope_id) DO NOTHING;

WITH grid AS (
    SELECT n, (n-1)%25 AS cell,
        CASE WHEN n<=25 THEN 'A' ELSE 'B' END AS scope_code,
        661000 + ((n-1)/25)*2500 + ((n-1)%5)*60 AS x,
        760000 + (((n-1)%25)/5)*60 AS y,
        CASE WHEN n<=20 THEN 1 WHEN n<=30 THEN 3 WHEN n<=38 THEN 5 WHEN n<=45 THEN 13 ELSE 25 END AS use_code
    FROM generate_series(1,50) n
), plots AS (
    SELECT *, ST_MakeEnvelope(x,y,x+60,y+(CASE WHEN cell IN (0,1) THEN 40 ELSE 42+(cell%6)*3 END),22992) AS outer_shape
    FROM grid
), shapes AS (
    SELECT *, ST_Multi(CASE
        WHEN cell=5 THEN ST_Difference(outer_shape,ST_MakeEnvelope(x+15,y+12,x+30,y+25,22992))
        WHEN cell=6 THEN ST_Collect(ST_MakeEnvelope(x,y,x+27,y+42,22992),ST_MakeEnvelope(x+32,y,x+59,y+42,22992))
        ELSE outer_shape END) AS geometry
    FROM plots
), inserted AS (
    INSERT INTO gis.cp_parcel (id,parcel_number,district_name,project_name,developer_name,data_provider,status_id,
            landuse_type_id,"Shape")
    SELECT 2050000+n,CASE WHEN cell=0 THEN 'MU 20' ELSE 'CITY ' || scope_code || '-' || (cell+1) END,
        'City 50 district ' || scope_code,'City 50 training parcels',
        CASE WHEN cell%4=0 THEN NULL ELSE 'Training developer ' || (cell%4+1) END,
        'ACUD city50',1+(cell%3),s.use_code,geometry
    FROM shapes s
    WHERE NOT EXISTS (SELECT FROM demo.feature_keys k WHERE k.fixture_key='city50-' || s.n)
    RETURNING id,feature_id
), tracked AS (
    INSERT INTO demo.feature_keys (fixture_key,feature_id)
    SELECT 'city50-' || (id-2050000),feature_id FROM inserted RETURNING feature_id
)
INSERT INTO auth.feature_scopes
SELECT i.feature_id,CASE WHEN i.id<=2050025 THEN 'a6100000-0000-4000-8000-000000000001'
    ELSE 'a6100000-0000-4000-8000-000000000002' END::uuid
FROM inserted i JOIN tracked USING (feature_id);

DO $$
BEGIN
    IF (SELECT count(*) FROM demo.feature_keys WHERE fixture_key ~ '^city50-[0-9]+$')<>50 THEN
        RAISE EXCEPTION 'The city50 fixture registry is incomplete';
    END IF;
END $$;
