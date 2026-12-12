-- Microsoft Global ML Building Footprints, Egypt quadkey 122121123 (2026-02-03), CDLA-Permissive-2.0.
-- Preserve links, and leave geometries already moved out of their synthetic grid cell alone.
WITH footprints AS (
    SELECT n, public.ST_Multi(public.ST_CollectionExtract(public.ST_MakeValid(
        public.ST_Transform(public.ST_SetSRID(public.ST_GeomFromGeoJSON(geometry::text),4326),22992)),3)) AS shape
    FROM jsonb_array_elements($footprints$__ROUND7_FOOTPRINTS__$footprints$::jsonb)
    WITH ORDINALITY AS features(geometry,n)
), bounds AS (
    SELECT *, public.ST_Area(shape) AS area, public.ST_Perimeter(shape) AS perimeter,
        686000 + ((n-1)/25)*340 + ((n-1)%5)*65 AS legacy_x,
        811200 + (((n-1)%25)/5)*65 AS legacy_y
    FROM footprints
), updated AS (
    UPDATE gis.cp_parcel p
    SET "Shape" = b.shape, source = 'Microsoft Global ML Building Footprints — demonstration footprint (CDLA-Permissive-2.0)',
        data_provider = 'Microsoft Global ML Building Footprints', last_data_provider = 'Microsoft Global ML Building Footprints',
        district_id = (1 + (b.n-1)%5)::int,
        district_name = CASE (b.n-1)%5
            WHEN 0 THEN 'حي المال والأعمال — CBD'
            WHEN 1 THEN 'الحي الحكومي — Ministries'
            WHEN 2 THEN 'الحي السكني السابع — R7'
            WHEN 3 THEN 'الحي السكني الثامن — R8'
            ELSE 'محور بن زايد الشمالي — Bin Zayed' END,
        total_area = round(b.area::numeric,2)::double precision,
        net_area = round((b.area * 0.82)::numeric,2)::double precision,
        financial_area = round((b.area * 0.90)::numeric,2)::double precision,
        gross_area_feddan = round((b.area / 4200.83)::numeric,3)::double precision,
        net_area_feddan = round(((b.area * 0.82) / 4200.83)::numeric,3)::double precision,
        financial_area_feddan = round(((b.area * 0.90) / 4200.83)::numeric,3)::double precision,
        "Shape_Area" = round(b.area::numeric,2)::double precision,
        "geom_Area" = round(b.area::numeric,2)::double precision,
        "Shape_Length" = round(b.perimeter::numeric,2)::double precision,
        "geom_Length" = round(b.perimeter::numeric,2)::double precision
    FROM bounds b JOIN demo.feature_keys k ON k.fixture_key = 'city50-' || b.n
    WHERE p.feature_id = k.feature_id AND b.area >= 25 AND public.ST_IsValid(b.shape)
        AND public.ST_XMin(p."Shape") = b.legacy_x AND public.ST_YMin(p."Shape") = b.legacy_y
        AND public.ST_XMax(p."Shape") = b.legacy_x + 56 AND public.ST_YMax(p."Shape") <= b.legacy_y + 59
    RETURNING p.feature_id
)
UPDATE catalog.map_revision SET revision = revision + 1
WHERE singleton AND EXISTS (SELECT FROM updated);
INSERT INTO operations.layout_templates
    (name, orientation, background_bytes, mime_type, width_px, height_px, slots_json, created_by, is_active)
VALUES (
    'ACUD Standard Map Layout', 'landscape',
    decode('89504e470d0a1a0a0000000d4948445200000001000000010802000000907753de0000000c49444154789c63f8ffff3f0005fe02fe0def46b80000000049454e44ae426082','hex'),
    'image/png', 1440, 900,
    '[{"key":"map","label":"Map (EPSG:22992)","xPct":2.22,"yPct":15.55,"wPct":75.69,"hPct":80.44},{"key":"legend","label":"Legend","xPct":79.16,"yPct":20,"wPct":18.61,"hPct":25},{"key":"parcel_number","label":"Parcel metadata","xPct":79.16,"yPct":59,"wPct":18.61,"hPct":23}]'::jsonb,
    NULL, true
) ON CONFLICT (name) DO NOTHING;
