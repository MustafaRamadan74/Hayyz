SELECT demo.ensure_city_domain();
SELECT set_config('hayyiz.seed_feature_id', 'allow', true);

INSERT INTO auth.scopes VALUES
    ('a6100000-0000-4000-8000-000000000001','A','Demo scope A'),
    ('a6100000-0000-4000-8000-000000000002','B','Demo scope B')
ON CONFLICT (scope_id) DO NOTHING;

WITH grid AS (
    SELECT n, (n-1)%25 AS cell,
        CASE WHEN n<=25 THEN 'A' ELSE 'B' END AS scope_code,
        ('c5000000-0000-4000-8000-' || lpad(n::text, 12, '0'))::uuid AS deterministic_feature_id,
        CASE
            WHEN n%10 IN (4,8) THEN 12
            WHEN n%10 = 9 THEN 5
            WHEN n%5 = 0 THEN 41
            WHEN n%3 = 0 THEN 3
            ELSE 1
        END AS use_code,
        CASE
            WHEN n%10 = 4 THEN 1218
            WHEN n%10 = 8 THEN 1217
            WHEN n%10 = 9 THEN 520
            WHEN n%3 = 0 THEN 301
            ELSE 105
        END AS sec_use_code,
        CASE
            WHEN n%10 IN (4,8,9) THEN 2
            WHEN n%4 = 0 THEN 4
            ELSE 1 + (((n-1)%25)%3)
        END AS alloc_status_id
    FROM generate_series(1,50) n
), shapes AS (
    SELECT grid.*, footprint.geometry
    FROM grid
    JOIN LATERAL (
        SELECT public.ST_Multi(public.ST_CollectionExtract(public.ST_MakeValid(
            public.ST_Transform(public.ST_SetSRID(public.ST_GeomFromGeoJSON(feature::text),4326),22992)),3)) AS geometry
        FROM jsonb_array_elements($footprints$__ROUND7_FOOTPRINTS__$footprints$::jsonb)
        WITH ORDINALITY AS records(feature, position)
        WHERE position = grid.n
    ) footprint ON public.ST_IsValid(footprint.geometry) AND public.ST_Area(footprint.geometry) >= 25
), inserted AS (
    INSERT INTO gis.cp_parcel (
        feature_id, id, parcel_number, district_id, district_name, project_name, developer_name,
        contractor_name, consultant_name, data_provider, last_data_provider, source,
        status_id, landuse_type_id, specific_landuse_id, license_status, distinct_field,
        statement_of_validity, violation_status, violation_description,
        total_area, net_area, financial_area, gross_area_feddan, net_area_feddan, financial_area_feddan,
        "Shape_Area", "Shape_Length", "geom_Area", "geom_Length",
        setback, max_height, max_height_floors, density_of_people, parking_lot_capacity, parking_lot_need,
        "Shape"
    )
    SELECT
        deterministic_feature_id,
        2050000 + n,
        'NAC-' || scope_code || '-' || lpad((cell+1)::text, 2, '0'),
        1 + ((n - 1) % 5),
        CASE (n - 1) % 5
            WHEN 0 THEN 'حي المال والأعمال — CBD'
            WHEN 1 THEN 'الحي الحكومي — Ministries'
            WHEN 2 THEN 'الحي السكني السابع — R7'
            WHEN 3 THEN 'الحي السكني الثامن — R8'
            ELSE 'محور بن زايد الشمالي — Bin Zayed'
        END,
        CASE
            WHEN s.use_code IN (12, 5) THEN 'مجمع مرافق وخدمات العاصمة الإدارية — القطاع ' || (1 + (n % 4))
            WHEN s.alloc_status_id = 4 OR s.use_code = 41 THEN 'طرح استثماري متاح — منطقة R' || (7 + (n % 2))
            ELSE 'كمبوند ومشروع العاصمة الإدارية NAC-' || lpad(n::text, 2, '0')
        END,
        CASE (n - 1) % 6
            WHEN 0 THEN 'شركة طلعت مصطفى القابضة — TMG'
            WHEN 1 THEN 'بالم هيلز للتعمير — Palm Hills'
            WHEN 2 THEN 'سيتي إيدج للتطوير العقاري — City Edge'
            WHEN 3 THEN 'إعمار مصر للتنمية — Emaar Misr'
            WHEN 4 THEN 'حسن علام العقارية — Hassan Allam'
            ELSE 'ماونتن فيو للتنمية — Mountain View'
        END,
        CASE (n - 1) % 5
            WHEN 0 THEN 'أوراسكوم للإنشاءات — Orascom'
            WHEN 1 THEN 'المقاولون العرب — Arab Contractors'
            WHEN 2 THEN 'حسن علام للإنشاءات — HAC'
            WHEN 3 THEN 'ريدكون للتعمير — Redcon'
            ELSE 'رواد الهندسة الحديثة — Rowad'
        END,
        CASE (n - 1) % 5
            WHEN 0 THEN 'دار الهندسة — Dar Al-Handasah'
            WHEN 1 THEN 'مكتب صبور للاستشارات — Sabbour'
            WHEN 2 THEN 'إيكوم للاستشارات — AECOM Egypt'
            WHEN 3 THEN 'شاكر للاستشارات الهندسية — Shaker'
            ELSE 'مجموعة ECG الهندسية — ECG'
        END,
        'Microsoft Global ML Building Footprints',
        'Microsoft Global ML Building Footprints',
        'Microsoft Global ML Building Footprints — demonstration footprint (CDLA-Permissive-2.0)',
        alloc_status_id,
        s.use_code,
        s.sec_use_code,
        CASE WHEN alloc_status_id = 4 OR s.use_code = 41 THEN 0 ELSE 1 END,
        1 + (n % 2),
        1,
        CASE WHEN n % 11 = 0 THEN 1 ELSE 0 END,
        CASE WHEN n % 11 = 0 THEN 'ملاحظة ارتداد واجهة قيد التسوية' ELSE 'لا توجد مخالفات بنائية' END,
        round(ST_Area(geometry)::numeric, 2)::double precision,
        round((ST_Area(geometry)*0.82)::numeric, 2)::double precision,
        round((ST_Area(geometry)*0.90)::numeric, 2)::double precision,
        round((ST_Area(geometry)/4200.83)::numeric, 3)::double precision,
        round(((ST_Area(geometry)*0.82)/4200.83)::numeric, 3)::double precision,
        round(((ST_Area(geometry)*0.90)/4200.83)::numeric, 3)::double precision,
        round(ST_Area(geometry)::numeric, 2)::double precision,
        round(ST_Perimeter(geometry)::numeric, 2)::double precision,
        round(ST_Area(geometry)::numeric, 2)::double precision,
        round(ST_Perimeter(geometry)::numeric, 2)::double precision,
        4.5,
        CASE WHEN s.use_code = 3 THEN 120.0 ELSE 32.0 END,
        CASE WHEN s.use_code = 3 THEN 30 ELSE 8 END,
        240,
        round((ST_Area(geometry)/18.0)::numeric, 0)::double precision,
        'مستوفٍ لاشتراطات الجراجات',
        geometry
    FROM shapes s
    WHERE NOT EXISTS (SELECT FROM demo.feature_keys k WHERE k.fixture_key='city50-' || s.n)
    ON CONFLICT (feature_id) DO NOTHING
    RETURNING id,feature_id
), tracked AS (
    INSERT INTO demo.feature_keys (fixture_key,feature_id)
    SELECT 'city50-' || (id-2050000),feature_id FROM inserted
    ON CONFLICT DO NOTHING
    RETURNING feature_id
)
INSERT INTO auth.feature_scopes
SELECT i.feature_id,CASE WHEN i.id<=2050025 THEN 'a6100000-0000-4000-8000-000000000001'
    ELSE 'a6100000-0000-4000-8000-000000000002' END::uuid
FROM inserted i JOIN tracked USING (feature_id)
ON CONFLICT DO NOTHING;

DO $$
BEGIN
    IF (SELECT count(*) FROM demo.feature_keys WHERE fixture_key ~ '^city50-[0-9]+$')<>50 THEN
        RAISE EXCEPTION 'The city50 fixture registry is incomplete';
    END IF;
END $$;
