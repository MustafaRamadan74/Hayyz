-- Fix regex bug where substring(fixture_key FROM '[0-9]+') extracted '50' from 'city50-*',
-- collapsing all 50 NAC parcels into NAC-B-25. Spread parcels cleanly into NAC-A-01..25 and NAC-B-01..25.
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
),
recalc AS (
    SELECT
        feature_id,
        'NAC-' || scope_code || '-' || lpad((cell + 1)::text, 2, '0') AS next_number,
        nac_shape,
        public.ST_Area(nac_shape) AS calc_area,
        public.ST_Perimeter(nac_shape) AS calc_perim
    FROM city_multi
)
UPDATE gis.cp_parcel p
SET
    "Shape" = r.nac_shape,
    parcel_number = r.next_number,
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
    parking_lot_capacity = round((r.calc_area / 18.0)::numeric, 0)::double precision
FROM recalc r
WHERE p.feature_id = r.feature_id;

UPDATE catalog.map_revision SET revision = revision + 1 WHERE singleton;
