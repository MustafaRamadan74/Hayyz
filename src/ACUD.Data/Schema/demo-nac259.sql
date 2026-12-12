-- Add the supplied inventory to the existing demo. Its source identifiers do not map to legacy parcels.
SELECT set_config('hayyiz.seed_feature_id', 'allow', true);

CREATE TEMP TABLE nac259_input ON COMMIT DROP AS
WITH features AS (
    SELECT f->'properties' AS p,
           public.ST_Multi(public.ST_CollectionExtract(public.ST_MakeValid(
               public.ST_Transform(public.ST_SetSRID(public.ST_GeomFromGeoJSON((f->'geometry')::text),4326),22992)),3)) AS shape
    FROM jsonb_array_elements($nac259$__NAC259_GEOJSON__$nac259$::jsonb->'features') f
)
SELECT p->>'parcel_code' AS code, p->>'landuse' AS source_use, p->>'source' AS provenance,
       nullif(trim(p->>'name_ar'),'') AS name_ar, nullif(trim(p->>'name_en'),'') AS name_en,
       shape, round(public.ST_Area(shape)::numeric,2)::double precision AS area,
       round((public.ST_Area(shape)/4200.83)::numeric,3)::double precision AS feddan,
       round(public.ST_Perimeter(shape)::numeric,2)::double precision AS perimeter
FROM features;

DO $$
BEGIN
    IF (SELECT count(*) FROM pg_temp.nac259_input)<>259
       OR (SELECT count(DISTINCT code) FROM pg_temp.nac259_input)<>259
       OR EXISTS (SELECT FROM pg_temp.nac259_input WHERE code !~ '^NAC-L-[0-9]{3}$' OR
           public.ST_IsEmpty(shape) OR NOT public.ST_IsValid(shape) OR area<=0 OR
           source_use NOT IN ('residential','commercial','government','religious','industrial','institutional','construction')) THEN
        RAISE EXCEPTION 'Unexpected NAC seed geometry or identifiers';
    END IF;
    IF EXISTS (SELECT FROM pg_temp.nac259_input a JOIN pg_temp.nac259_input b ON a.code < b.code AND a.shape && b.shape
        WHERE public.ST_Relate(a.shape,b.shape,'2********')) THEN
        RAISE EXCEPTION 'NAC seed polygons have overlapping interiors';
    END IF;
    IF EXISTS (SELECT FROM gis.cp_parcel p JOIN pg_temp.nac259_input i ON upper(trim(p.parcel_number))=i.code
        WHERE NOT EXISTS (SELECT FROM demo.feature_keys k WHERE k.feature_id=p.feature_id AND k.fixture_key='nac259:'||i.code)) THEN
        RAISE EXCEPTION 'NAC source codes already belong to another set of records';
    END IF;
END;
$$;

WITH inserted AS (
    INSERT INTO gis.cp_parcel (feature_id,id,parcel_number,district_name,project_name,landuse_type_id,
        total_area,gross_area_feddan,"Shape_Area","Shape_Length","geom_Area","geom_Length",
        "Shape",source,data_provider,last_data_provider,date_created)
    SELECT md5('ACUD:nac259:'||i.code)::uuid, 2060000+substring(i.code from '[0-9]{3}$')::integer, i.code,
        CASE i.name_en
            WHEN 'Top Gov Ministries' THEN 'الحي الحكومي — Ministries'
            WHEN 'Central Business District' THEN 'حي المال والأعمال — CBD'
            WHEN 'Center Financial Fill' THEN 'حي المال والأعمال — CBD'
            WHEN 'Central Bank of Egypt' THEN 'حي المال والأعمال — CBD'
            WHEN 'Diplomatic & Cultural District' THEN 'الحي الدبلوماسي والثقافي — Diplomatic and Cultural'
            WHEN 'West Central Mixed' THEN 'غرب وسط العاصمة — West Central'
            WHEN 'Al Masa New Capital Hotel' THEN 'الماسة — Al Masa'
            ELSE 'الحي غير مذكور في المصدر — District not recorded' END,
        coalesce(nullif(concat_ws(' — ', i.name_ar, i.name_en),''),i.code),
        CASE i.source_use WHEN 'residential' THEN 1 WHEN 'commercial' THEN 3 WHEN 'religious' THEN 4
            WHEN 'government' THEN 13 WHEN 'industrial' THEN 15 WHEN 'institutional' THEN 24 ELSE 999 END,
        i.area,i.feddan,i.area,i.perimeter,i.area,i.perimeter,i.shape,
        concat('nac_real_lands_final.geojson; source=',i.provenance,'; landuse=',i.source_use),
        'nac_real_lands_final.geojson','nac_real_lands_final.geojson',clock_timestamp() AT TIME ZONE 'UTC'
    FROM pg_temp.nac259_input i
    WHERE NOT EXISTS (SELECT FROM demo.feature_keys k WHERE k.fixture_key='nac259:'||i.code)
    RETURNING feature_id,parcel_number
), tracked AS (
    INSERT INTO demo.feature_keys (fixture_key,feature_id)
    SELECT 'nac259:'||parcel_number,feature_id FROM inserted RETURNING feature_id
)
INSERT INTO auth.feature_scopes(feature_id,scope_id)
SELECT feature_id,'a6100000-0000-4000-8000-000000000001'::uuid FROM tracked;

DO $$
BEGIN
    IF (SELECT count(*) FROM demo.feature_keys k JOIN gis.cp_parcel p USING(feature_id)
        WHERE k.fixture_key='nac259:'||p.parcel_number)<>259 THEN
        RAISE EXCEPTION 'The NAC seed inventory is incomplete';
    END IF;
END;
$$;
