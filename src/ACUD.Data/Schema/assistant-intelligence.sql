-- Phase 01..06 Comprehensive Schema:
-- Arabic text normalization (pg_trgm), institutional aliases, GIN indexes,
-- persistent assistant sessions & messages, telemetry usage logs, streaming exports,
-- layout templates with mask & slot metadata, OR portfolio plans & automated followups,
-- and strictly scoped deterministic SQL read functions for hayyiz_api.

CREATE EXTENSION IF NOT EXISTS pg_trgm;

-- 1. Immutable Arabic & Numeral Normalizer (diacritics, tatweel, alef, teh marbuta, alef maqsura, Eastern digits).
CREATE OR REPLACE FUNCTION catalog.normalize_ar(text_in text)
RETURNS text
LANGUAGE sql
IMMUTABLE
PARALLEL SAFE
AS $$
    SELECT btrim(
        regexp_replace(
            translate(
                regexp_replace(
                    regexp_replace(
                        regexp_replace(
                            lower(COALESCE(text_in, '')),
                            U&'[\064B-\065F\0670\0640]', '', 'g'
                        ),
                        '[أإآ]', 'ا', 'g'
                    ),
                    '[ة]', 'ه', 'g'
                ),
                'ى٠١٢٣٤٥٦٧٨٩',
                'ي0123456789'
            ),
            '\s+', ' ', 'g'
        )
    );
$$;

-- 2. Institutional Synonyms & Entity Aliases Table
CREATE TABLE IF NOT EXISTS catalog.entity_aliases (
    alias_normalized text NOT NULL,
    entity_type text NOT NULL CHECK (entity_type IN ('district', 'developer', 'landuse')),
    canonical_value text NOT NULL,
    created_at timestamptz DEFAULT clock_timestamp(),
    CONSTRAINT pk_entity_aliases PRIMARY KEY (alias_normalized, entity_type)
);

-- Pre-seed verified institutional aliases mapped strictly to live ACUD NAC canonical names
INSERT INTO catalog.entity_aliases (alias_normalized, entity_type, canonical_value)
SELECT DISTINCT ON (catalog.normalize_ar(raw_alias), entity_type)
    catalog.normalize_ar(raw_alias),
    entity_type,
    canonical_value
FROM (VALUES
    -- Districts
    ('r7', 'district', 'الحي السكني السابع — R7'),
    ('r-7', 'district', 'الحي السكني السابع — R7'),
    ('الحي السابع', 'district', 'الحي السكني السابع — R7'),
    ('حي 7', 'district', 'الحي السكني السابع — R7'),
    ('حي ٧', 'district', 'الحي السكني السابع — R7'),
    ('الحي السكني 7', 'district', 'الحي السكني السابع — R7'),
    ('الحي السكني السابع', 'district', 'الحي السكني السابع — R7'),
    ('الحي السابع السكني', 'district', 'الحي السكني السابع — R7'),
    ('r8', 'district', 'الحي السكني الثامن — R8'),
    ('r-8', 'district', 'الحي السكني الثامن — R8'),
    ('الحي الثامن', 'district', 'الحي السكني الثامن — R8'),
    ('حي 8', 'district', 'الحي السكني الثامن — R8'),
    ('حي ٨', 'district', 'الحي السكني الثامن — R8'),
    ('الحي السكني 8', 'district', 'الحي السكني الثامن — R8'),
    ('الحي السكني الثامن', 'district', 'الحي السكني الثامن — R8'),
    ('cbd', 'district', 'حي المال والأعمال — CBD'),
    ('المال والاعمال', 'district', 'حي المال والأعمال — CBD'),
    ('حي المال والاعمال', 'district', 'حي المال والأعمال — CBD'),
    ('الاعمال المركزي', 'district', 'حي المال والأعمال — CBD'),
    ('منطقه الاعمال', 'district', 'حي المال والأعمال — CBD'),
    ('ministries', 'district', 'الحي الحكومي — Ministries'),
    ('الحي الحكومي', 'district', 'الحي الحكومي — Ministries'),
    ('حكومي', 'district', 'الحي الحكومي — Ministries'),
    ('حي الوزارات', 'district', 'الحي الحكومي — Ministries'),
    ('الوزارات', 'district', 'الحي الحكومي — Ministries'),
    ('bin zayed', 'district', 'محور بن زايد الشمالي — Bin Zayed'),
    ('بن زايد', 'district', 'محور بن زايد الشمالي — Bin Zayed'),
    ('محور بن زايد', 'district', 'محور بن زايد الشمالي — Bin Zayed'),
    ('بن زايد الشمالي', 'district', 'محور بن زايد الشمالي — Bin Zayed'),
    ('محمد بن زايد', 'district', 'محور بن زايد الشمالي — Bin Zayed'),
    -- Developers
    ('طلعت مصطفي', 'developer', 'شركة طلعت مصطفى القابضة — TMG'),
    ('tmg', 'developer', 'شركة طلعت مصطفى القابضة — TMG'),
    ('شركه طلعت مصطفي', 'developer', 'شركة طلعت مصطفى القابضة — TMG'),
    ('بالم هيلز', 'developer', 'بالم هيلز للتعمير — Palm Hills'),
    ('palm hills', 'developer', 'بالم هيلز للتعمير — Palm Hills'),
    ('بالم', 'developer', 'بالم هيلز للتعمير — Palm Hills'),
    ('اعمار', 'developer', 'إعمار مصر للتنمية — Emaar Misr'),
    ('اعمار مصر', 'developer', 'إعمار مصر للتنمية — Emaar Misr'),
    ('emaar', 'developer', 'إعمار مصر للتنمية — Emaar Misr'),
    ('ماونتن فيو', 'developer', 'ماونتن فيو للتنمية — Mountain View'),
    ('mountain view', 'developer', 'ماونتن فيو للتنمية — Mountain View'),
    ('سيتي ايدج', 'developer', 'سيتي إيدج للتطوير العقاري — City Edge'),
    ('city edge', 'developer', 'سيتي إيدج للتطوير العقاري — City Edge'),
    ('حسن علام', 'developer', 'حسن علام العقارية — Hassan Allam'),
    ('hassan allam', 'developer', 'حسن علام العقارية — Hassan Allam'),
    -- Land uses
    ('سكني', 'landuse', 'سكني'),
    ('residential', 'landuse', 'سكني'),
    ('سكن', 'landuse', 'سكني'),
    ('عمارات', 'landuse', 'سكني'),
    ('سكني مختلط', 'landuse', 'سكني مختلط'),
    ('مختلط', 'landuse', 'سكني مختلط'),
    ('mixed', 'landuse', 'سكني مختلط'),
    ('تجاري', 'landuse', 'تجاري'),
    ('commercial', 'landuse', 'تجاري'),
    ('محلات', 'landuse', 'تجاري'),
    ('اداري', 'landuse', 'خدمات إدارية'),
    ('خدمات اداريه', 'landuse', 'خدمات إدارية'),
    ('admin', 'landuse', 'خدمات إدارية'),
    ('تعليمي', 'landuse', 'خدمات تعليمية'),
    ('خدمات تعليميه', 'landuse', 'خدمات تعليمية'),
    ('education', 'landuse', 'خدمات تعليمية'),
    ('صحي', 'landuse', 'خدمات صحية'),
    ('خدمات صحيه', 'landuse', 'خدمات صحية'),
    ('health', 'landuse', 'خدمات صحية'),
    ('ديني', 'landuse', 'خدمات دينية'),
    ('خدمات دينيه', 'landuse', 'خدمات دينية'),
    ('مرافق', 'landuse', 'مرافق'),
    ('خدمات', 'landuse', 'مرافق'),
    ('اكشاك الكهرباء', 'landuse', 'مرافق'),
    ('كهرباء', 'landuse', 'مرافق'),
    ('utility', 'landuse', 'مرافق'),
    ('حديقه', 'landuse', 'حديقة خاصة'),
    ('حديقه خاصه', 'landuse', 'حديقة خاصة'),
    ('فضاء', 'landuse', 'أراضى فضاء'),
    ('اراضي فضاء', 'landuse', 'أراضى فضاء'),
    ('غير مخصص', 'landuse', 'أراضى فضاء'),
    ('vacant', 'landuse', 'أراضى فضاء')
) AS s(raw_alias, entity_type, canonical_value)
ORDER BY catalog.normalize_ar(raw_alias), entity_type
ON CONFLICT (alias_normalized, entity_type) DO UPDATE
SET canonical_value = EXCLUDED.canonical_value;

-- 3. High-Speed GIN Trigram Indexes (Arabic/Latin fuzzy & sub-15ms matching)
CREATE INDEX IF NOT EXISTS idx_parcel_number_trgm ON gis.cp_parcel USING gin (catalog.normalize_ar(parcel_number) gin_trgm_ops);
CREATE INDEX IF NOT EXISTS idx_district_name_trgm ON gis.cp_parcel USING gin (catalog.normalize_ar(district_name) gin_trgm_ops);
CREATE INDEX IF NOT EXISTS idx_developer_name_trgm ON gis.cp_parcel USING gin (catalog.normalize_ar(developer_name) gin_trgm_ops);
CREATE INDEX IF NOT EXISTS idx_project_name_trgm ON gis.cp_parcel USING gin (catalog.normalize_ar(project_name) gin_trgm_ops);
CREATE INDEX IF NOT EXISTS idx_documents_title_trgm ON docs.documents USING gin (catalog.normalize_ar(title) gin_trgm_ops);

-- 4. Persistent Chat Sessions & Structured Messages
CREATE TABLE IF NOT EXISTS operations.assistant_sessions (
    session_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES auth.users ("Id"),
    title text NOT NULL,
    is_pinned boolean NOT NULL DEFAULT false,
    is_archived boolean NOT NULL DEFAULT false,
    active_context_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    rolling_summary text,
    message_count int NOT NULL DEFAULT 0,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT clock_timestamp()
);

CREATE INDEX IF NOT EXISTS idx_assistant_sessions_user_lookup
    ON operations.assistant_sessions (user_id, is_archived, is_pinned DESC, updated_at DESC);

CREATE INDEX IF NOT EXISTS idx_assistant_sessions_title_trgm
    ON operations.assistant_sessions USING gin (catalog.normalize_ar(title) gin_trgm_ops);

CREATE TABLE IF NOT EXISTS operations.assistant_messages (
    message_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id uuid NOT NULL REFERENCES operations.assistant_sessions (session_id) ON DELETE CASCADE,
    turn_index int NOT NULL,
    role text NOT NULL CHECK (role IN ('user', 'assistant')),
    content_text text NOT NULL,
    tool_name text,
    tool_params_json jsonb,
    structured_payload_json jsonb,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    CONSTRAINT uq_session_turn UNIQUE (session_id, turn_index)
);

CREATE INDEX IF NOT EXISTS idx_assistant_messages_session_turn
    ON operations.assistant_messages (session_id, turn_index ASC);

-- 5. Official Layout Templates Table (with maskBackgroundColor & visual slot metadata)
CREATE TABLE IF NOT EXISTS operations.layout_templates (
    template_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL UNIQUE,
    orientation text NOT NULL CHECK (orientation IN ('portrait', 'landscape')),
    background_bytes bytea NOT NULL,
    mime_type text NOT NULL DEFAULT 'image/png',
    width_px integer NOT NULL CHECK (width_px > 0),
    height_px integer NOT NULL CHECK (height_px > 0),
    slots_json jsonb NOT NULL DEFAULT '[]'::jsonb,
    created_by uuid NOT NULL REFERENCES auth.users ("Id"),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    is_active boolean NOT NULL DEFAULT true
);

-- Seed 2 verified official ACUD templates (minimal valid white 1x1 PNG placeholder + full coordinate slots)
-- so Template Overlay Mode works out of the box and can be replaced/edited via Visual Slot Editor.
WITH seed_png AS (
    SELECT decode('89504e470d0a1a0a0000000d4948445200000001000000010802000000907753de0000000c49444154789c63f8ffff3f0005fe02fea7d655a70000000049454e44ae426082', 'hex') AS px
)
INSERT INTO operations.layout_templates (name, orientation, background_bytes, mime_type, width_px, height_px, slots_json, created_by, is_active)
SELECT v.name, v.orientation, seed_png.px, 'image/png', v.w, v.h, v.slots::jsonb, 'a6000000-0000-4000-8000-000000000007'::uuid, true
FROM seed_png
CROSS JOIN (VALUES
    (
        'ACUD Standard Architectural Sheet (Portrait)',
        'portrait',
        1240,
        1754,
        '[{"key":"map","label":"Parcel Vector Map","xPct":6,"yPct":14,"wPct":88,"hPct":50,"maskBackgroundColor":"#f8fafc","fontSizePx":14},{"key":"parcel_number","label":"Parcel Code","xPct":6,"yPct":4,"wPct":42,"hPct":7,"maskBackgroundColor":"#ffffff","fontSizePx":26,"fontWeight":800},{"key":"district_name","label":"District","xPct":52,"yPct":4,"wPct":42,"hPct":7,"maskBackgroundColor":"#ffffff","fontSizePx":18,"fontWeight":700},{"key":"total_area","label":"Area (m2 & Feddan)","xPct":6,"yPct":67,"wPct":42,"hPct":8,"maskBackgroundColor":"#f8fafc","fontSizePx":16,"fontWeight":700},{"key":"landuse","label":"Land Use & Project","xPct":52,"yPct":67,"wPct":42,"hPct":8,"maskBackgroundColor":"#f8fafc","fontSizePx":16,"fontWeight":600},{"key":"developer","label":"Developer & License","xPct":6,"yPct":78,"wPct":88,"hPct":12,"maskBackgroundColor":"#ffffff","fontSizePx":14,"fontWeight":500}]'
    ),
    (
        'ACUD Executive Board Brief Sheet (Landscape)',
        'landscape',
        1754,
        1240,
        '[{"key":"map","label":"Parcel Vector Map","xPct":4,"yPct":16,"wPct":58,"hPct":74,"maskBackgroundColor":"#f8fafc","fontSizePx":14},{"key":"parcel_number","label":"Parcel Code","xPct":4,"yPct":4,"wPct":58,"hPct":9,"maskBackgroundColor":"#ffffff","fontSizePx":28,"fontWeight":800},{"key":"district_name","label":"District","xPct":65,"yPct":16,"wPct":31,"hPct":12,"maskBackgroundColor":"#f8fafc","fontSizePx":18,"fontWeight":700},{"key":"total_area","label":"Area (m2 & Feddan)","xPct":65,"yPct":31,"wPct":31,"hPct":15,"maskBackgroundColor":"#f8fafc","fontSizePx":16,"fontWeight":700},{"key":"landuse","label":"Land Use & Zoning","xPct":65,"yPct":49,"wPct":31,"hPct":15,"maskBackgroundColor":"#f8fafc","fontSizePx":15,"fontWeight":600},{"key":"developer","label":"Developer & Compliance","xPct":65,"yPct":67,"wPct":31,"hPct":23,"maskBackgroundColor":"#f8fafc","fontSizePx":14,"fontWeight":500}]'
    )
) AS v(name, orientation, w, h, slots)
WHERE EXISTS (SELECT 1 FROM auth.users u WHERE u."Id" = 'a6000000-0000-4000-8000-000000000007'::uuid)
ON CONFLICT (name) DO NOTHING;

-- 6. Export Query Snapshots & 24h Temporary Pagination Tokens
CREATE TABLE IF NOT EXISTS operations.assistant_exports (
    export_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES auth.users ("Id"),
    tool_name text NOT NULL,
    query_params jsonb NOT NULL DEFAULT '{}'::jsonb,
    summary_snapshot jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    expires_at timestamptz NOT NULL DEFAULT (clock_timestamp() + interval '24 hours')
);

CREATE INDEX IF NOT EXISTS idx_assistant_exports_lookup
    ON operations.assistant_exports (user_id, expires_at DESC);

-- 7. OpenRouter Cost Telemetry & Hallucination Guard Audit Log
CREATE TABLE IF NOT EXISTS operations.assistant_usage_logs (
    log_id bigserial PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES auth.users ("Id"),
    tool_name text NOT NULL,
    fast_path boolean NOT NULL DEFAULT false,
    prompt_tokens integer NOT NULL DEFAULT 0,
    completion_tokens integer NOT NULL DEFAULT 0,
    cached_tokens integer NOT NULL DEFAULT 0,
    latency_ms integer NOT NULL DEFAULT 0,
    verifier_passed boolean NOT NULL DEFAULT true,
    status text NOT NULL DEFAULT 'success',
    estimated_cost_usd numeric(12, 6) NOT NULL DEFAULT 0,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp()
);

CREATE INDEX IF NOT EXISTS idx_assistant_usage_user_time
    ON operations.assistant_usage_logs (user_id, created_at DESC);

-- 8. Advanced OR Portfolio Plans & Automated Parcel Follow-ups
CREATE TABLE IF NOT EXISTS operations.portfolio_plans (
    plan_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    scope_id uuid NOT NULL REFERENCES auth.scopes (scope_id),
    created_by uuid NOT NULL REFERENCES auth.users ("Id"),
    params_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    result_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    status text NOT NULL DEFAULT 'draft' CHECK (status IN ('draft', 'adopted', 'archived')),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp()
);

CREATE INDEX IF NOT EXISTS idx_portfolio_plans_created
    ON operations.portfolio_plans (created_by, created_at DESC);

CREATE TABLE IF NOT EXISTS operations.parcel_followups (
    followup_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    plan_id uuid REFERENCES operations.portfolio_plans (plan_id) ON DELETE CASCADE,
    feature_id uuid NOT NULL REFERENCES gis.feature_registry (feature_id),
    action_type text NOT NULL CHECK (action_type IN ('track', 'release', 'service', 'hold')),
    status text NOT NULL DEFAULT 'open' CHECK (status IN ('open', 'in_progress', 'resolved', 'closed')),
    target_date date,
    notes text,
    updated_at timestamptz NOT NULL DEFAULT clock_timestamp()
);

CREATE INDEX IF NOT EXISTS idx_parcel_followups_open
    ON operations.parcel_followups (status, updated_at DESC);

-- 9. Deterministic Feddan Factor Function & Strict Read Functions (Section 4.4)
--    All calculations execute purely in PostgreSQL / PostGIS with 4200.8335 m2 per Feddan.

CREATE OR REPLACE FUNCTION gis.parcel_health_scores(actor uuid)
RETURNS TABLE (
    feature_id uuid,
    parcel_number text,
    district_name text,
    developer_name text,
    landuse_label text,
    category text,
    score integer,
    color_band text,
    status_label_en text,
    status_label_ar text,
    license_status integer,
    violation_status integer,
    docs_count integer,
    open_tasks integer,
    area_sqm double precision,
    area_feddan double precision,
    centroid_x double precision,
    centroid_y double precision,
    value_at_risk double precision,
    release_value double precision,
    reasons jsonb
)
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = gis, catalog, auth, ref, review, docs, operations, public, pg_temp
AS $$
    WITH allowed_scopes AS MATERIALIZED (
        SELECT DISTINCT g.scope_id
        FROM auth.effective_grants g
        WHERE g.user_id = actor AND g.layer_id = 'cp_parcel' AND g.action = 'View'
    ),
    scoped AS MATERIALIZED (
        SELECT DISTINCT ON (p.feature_id)
            p.feature_id,
            coalesce(nullif(btrim(p.parcel_number), ''), p."OBJECTID"::text) AS parcel_number,
            coalesce(nullif(btrim(p.district_name), ''), 'غير محدد') AS district_name,
            nullif(btrim(p.developer_name), '') AS developer_name,
            coalesce(nullif(btrim(pu.label), ''), CASE WHEN p.landuse_type_id IS NOT NULL THEN 'استخدام ' || p.landuse_type_id::text ELSE 'غير محدد' END) AS landuse_label,
            p.landuse_type_id,
            p.status_id,
            coalesce(p.license_status, 0)::int AS license_status,
            coalesce(p.violation_status, 0)::int AS violation_status,
            p.allocationd_date,
            p.implementation_period,
            round(coalesce(nullif(p.total_area, 0), public.ST_Area(p."Shape"))::numeric, 2)::double precision AS area_sqm,
            round((coalesce(nullif(p.total_area, 0), public.ST_Area(p."Shape")) / 4200.8335)::numeric, 4)::double precision AS area_feddan,
            public.ST_X(public.ST_Centroid(p."Shape"))::double precision AS centroid_x,
            public.ST_Y(public.ST_Centroid(p."Shape"))::double precision AS centroid_y,
            CASE
                WHEN p.landuse_type_id IN (4,5,6,7,8,9,10,11,12,13,16,18,19,20,21,22,23,29)
                     OR p.specific_landuse_id IN (1216,1217,1218,40001,40002)
                THEN 'utility'
                WHEN p.status_id = 4
                     OR p.landuse_type_id = 41
                     OR (p.status_id IS NULL AND p.allocationd_date IS NULL AND nullif(btrim(p.developer_name), '') IS NULL)
                THEN 'untransacted'
                ELSE 'transacted'
            END AS category
        FROM gis.cp_parcel p
        JOIN gis.feature_registry r USING (feature_id)
        JOIN auth.feature_scopes fs USING (feature_id)
        JOIN allowed_scopes a ON a.scope_id = fs.scope_id
        LEFT JOIN ref.primary_use pu ON pu.code = p.landuse_type_id
        WHERE NOT r.archived
        ORDER BY p.feature_id
    ),
    enriched AS (
        SELECT
            s.*,
            (SELECT count(*)::int FROM docs.feature_documents fd WHERE fd.feature_id = s.feature_id) AS docs_count,
            (SELECT count(*)::int FROM operations.ticket_features tf JOIN operations.tasks t USING (ticket_id)
             WHERE tf.feature_id = s.feature_id AND t.completed_at IS NULL) AS open_tasks,
            EXISTS (SELECT 1 FROM operations.feature_removal_requests fr
                    WHERE fr.feature_id = s.feature_id AND fr.status = 'pending') AS has_pending_removal
        FROM scoped s
    ),
    scored AS (
        SELECT
            e.*,
            CASE
                WHEN e.category = 'untransacted' THEN
                    greatest(35, least(84,
                        78
                        - CASE WHEN e.violation_status > 0 THEN 35 ELSE 0 END
                        - CASE WHEN e.has_pending_removal THEN 20 ELSE 0 END
                        - least(12, e.open_tasks * 6)
                    ))
                WHEN e.category = 'utility' THEN
                    greatest(25, least(100,
                        94
                        - CASE WHEN e.violation_status > 0 THEN 32 ELSE 0 END
                        - CASE WHEN e.license_status NOT IN (1, 3) THEN 14 ELSE 0 END
                        - CASE WHEN e.docs_count = 0 THEN 10 ELSE 0 END
                        - least(16, e.open_tasks * 8)
                    ))
                ELSE
                    greatest(10, least(100,
                        100
                        - CASE WHEN e.violation_status > 0 THEN 32 ELSE 0 END
                        - CASE WHEN e.license_status = 0 THEN 26 WHEN e.license_status = 2 THEN 18 ELSE 0 END
                        - CASE WHEN e.status_id = 3 THEN 20 WHEN e.status_id = 2 THEN 10 ELSE 0 END
                        - CASE WHEN e.docs_count = 0 THEN 12 ELSE 0 END
                        - CASE WHEN e.developer_name IS NULL THEN 10 ELSE 0 END
                        - least(16, e.open_tasks * 8)
                    ))
            END::int AS computed_score
        FROM enriched e
    )
    SELECT
        s.feature_id,
        s.parcel_number,
        s.district_name,
        s.developer_name,
        s.landuse_label,
        s.category,
        s.computed_score AS score,
        CASE
            WHEN s.computed_score >= 85 THEN 'Green'
            WHEN s.computed_score >= 70 THEN 'Blue'
            WHEN s.computed_score >= 50 THEN 'Yellow'
            ELSE 'Red'
        END AS color_band,
        CASE
            WHEN s.computed_score >= 85 THEN 'Stable & Compliant'
            WHEN s.computed_score >= 70 THEN 'Ready for Release'
            WHEN s.computed_score >= 50 THEN 'Under Follow-Up'
            ELSE 'Critical / Stalled'
        END AS status_label_en,
        CASE
            WHEN s.computed_score >= 85 THEN 'مستقرة ومنتظمة'
            WHEN s.computed_score >= 70 THEN 'جاهزة للطرح'
            WHEN s.computed_score >= 50 THEN 'تحت المتابعة'
            ELSE 'متعثرة / أولوية قصوى'
        END AS status_label_ar,
        s.license_status,
        s.violation_status,
        s.docs_count,
        s.open_tasks,
        s.area_sqm,
        s.area_feddan,
        s.centroid_x,
        s.centroid_y,
        round(((100 - s.computed_score) * least(greatest(s.area_sqm, 1000), 100000) * 0.00015)::numeric, 2)::double precision AS value_at_risk,
        round((CASE WHEN s.category = 'untransacted' OR s.computed_score BETWEEN 70 AND 84
                    THEN least(greatest(s.area_sqm, 1000), 100000) * 0.0025
                    ELSE least(greatest(s.area_sqm, 1000), 100000) * 0.0005 END)::numeric, 2)::double precision AS release_value,
        jsonb_strip_nulls(jsonb_build_object(
            'violation', CASE WHEN s.violation_status > 0 THEN 'مخالفة إنشائية مسجلة' END,
            'license', CASE WHEN s.category <> 'untransacted' AND s.license_status = 0 THEN 'بدون ترخيص بناء'
                            WHEN s.category <> 'untransacted' AND s.license_status = 2 THEN 'ترخيص قيد المراجعة / التأخير' END,
            'status', CASE WHEN s.status_id = 3 THEN 'حالة تعثر / تجميد متابعة' WHEN s.status_id = 2 THEN 'تحت التنفيذ والمتابعة' END,
            'docs', CASE WHEN s.category <> 'untransacted' AND s.docs_count = 0 THEN 'نقص مستندات تعاقدية أو هندسية' END,
            'openTasks', CASE WHEN s.open_tasks > 0 THEN s.open_tasks || ' مهام مفتوحة' END
        )) AS reasons
    FROM scored s;
$$;

-- Resolve Institutional Alias helper (used by parcel search, compare, table filter, and audit)
CREATE OR REPLACE FUNCTION catalog.resolve_alias(entity_kind text, raw_value text)
RETURNS text
LANGUAGE sql
STABLE
AS $$
    SELECT coalesce(
        (SELECT a.canonical_value
         FROM catalog.entity_aliases a
         WHERE a.entity_type = entity_kind
           AND a.alias_normalized = catalog.normalize_ar(raw_value)
         LIMIT 1),
        NULLIF(btrim(raw_value), '')
    );
$$;

-- Strictly scoped Search Function for Assistant Tool #1 (search_parcels)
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
    matched AS (
        SELECT b.*,
               CASE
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

-- Strictly scoped Comparison Function for Assistant Tool #5 (compare_entities)
CREATE OR REPLACE FUNCTION gis.assistant_compare(
    actor uuid,
    p_entity_type text,
    p_entity_ids text[]
)
RETURNS text
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = gis, catalog, auth, ref, docs, operations, public, pg_temp
AS $$
    WITH requested AS (
        SELECT ord,
               btrim(raw_id) AS raw_input,
               catalog.resolve_alias(
                   CASE WHEN p_entity_type IN ('district', 'developer') THEN p_entity_type ELSE 'district' END,
                   raw_id
               ) AS resolved_name
        FROM unnest(coalesce(p_entity_ids, ARRAY[]::text[])) WITH ORDINALITY AS t(raw_id, ord)
        WHERE NULLIF(btrim(raw_id), '') IS NOT NULL
    ),
    scoped AS (
        SELECT hs.*,
               p.net_area,
               catalog.normalize_ar(hs.parcel_number) AS norm_parcel,
               catalog.normalize_ar(hs.district_name) AS norm_dist,
               catalog.normalize_ar(hs.developer_name) AS norm_dev
        FROM gis.parcel_health_scores(actor) hs
        JOIN gis.cp_parcel p USING (feature_id)
    ),
    per_entity AS (
        SELECT
            r.ord,
            r.raw_input,
            r.resolved_name,
            count(s.feature_id)::int AS parcel_count,
            coalesce(round(sum(s.area_sqm)::numeric, 2), 0)::double precision AS total_area_sqm,
            coalesce(round(sum(coalesce(s.net_area, s.area_sqm * 0.82))::numeric, 2), 0)::double precision AS net_area_sqm,
            coalesce(round((sum(s.area_sqm) / 4200.8335)::numeric, 4), 0)::double precision AS total_area_feddan,
            coalesce(round((sum(coalesce(s.net_area, s.area_sqm * 0.82)) / 4200.8335)::numeric, 4), 0)::double precision AS net_area_feddan,
            count(*) FILTER (WHERE s.category = 'transacted')::int AS transacted_count,
            count(*) FILTER (WHERE s.license_status IN (1, 3))::int AS licensed_count,
            count(*) FILTER (WHERE s.violation_status > 0)::int AS violation_count,
            coalesce(round(avg(s.score)::numeric, 1), 0)::double precision AS avg_health_score,
            coalesce(array_agg(s.feature_id) FILTER (WHERE s.feature_id IS NOT NULL), ARRAY[]::uuid[]) AS feature_ids
        FROM requested r
        LEFT JOIN scoped s ON (
            (p_entity_type = 'parcel' AND (
                s.feature_id::text = r.raw_input
                OR s.norm_parcel = catalog.normalize_ar(r.raw_input)
            ))
            OR (p_entity_type = 'district' AND s.norm_dist LIKE '%' || catalog.normalize_ar(r.resolved_name) || '%')
            OR (p_entity_type = 'developer' AND s.norm_dev LIKE '%' || catalog.normalize_ar(r.resolved_name) || '%')
        )
        GROUP BY r.ord, r.raw_input, r.resolved_name
        ORDER BY r.ord
    )
    SELECT jsonb_build_object(
        'entityType', p_entity_type,
        'feddanFactor', 4200.8335,
        'items', coalesce((SELECT jsonb_agg(jsonb_build_object(
            'requestedInput', raw_input,
            'resolvedEntity', resolved_name,
            'registeredInSystem', parcel_count > 0,
            'parcelCount', parcel_count,
            'totalAreaSqM', total_area_sqm,
            'netAreaSqM', net_area_sqm,
            'totalAreaFeddan', total_area_feddan,
            'netAreaFeddan', net_area_feddan,
            'transactedCount', transacted_count,
            'transactedPercent', CASE WHEN parcel_count > 0 THEN round((transacted_count * 100.0 / parcel_count)::numeric, 1)::double precision ELSE 0 END,
            'licensedCount', licensed_count,
            'licensedPercent', CASE WHEN parcel_count > 0 THEN round((licensed_count * 100.0 / parcel_count)::numeric, 1)::double precision ELSE 0 END,
            'violationCount', violation_count,
            'avgHealthScore', avg_health_score,
            'featureIds', feature_ids
        ) ORDER BY ord) FROM per_entity), '[]'::jsonb)
    )::text;
$$;

-- Strictly scoped Category-Aware Data Quality Audit Function for Assistant Tool #8 (run_data_quality_audit)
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

-- 10. Revoke default PUBLIC execution & Grant least-privilege runtime access to hayyiz_api
REVOKE ALL ON FUNCTION catalog.normalize_ar(text) FROM PUBLIC;
REVOKE ALL ON FUNCTION catalog.resolve_alias(text, text) FROM PUBLIC;
REVOKE ALL ON FUNCTION gis.parcel_health_scores(uuid) FROM PUBLIC;
REVOKE ALL ON FUNCTION gis.assistant_search_parcels(uuid, text, text, text, text, double precision, double precision, double precision, double precision, text, boolean, integer) FROM PUBLIC;
REVOKE ALL ON FUNCTION gis.assistant_compare(uuid, text, text[]) FROM PUBLIC;
REVOKE ALL ON FUNCTION gis.assistant_data_quality_audit(uuid, text, text, integer) FROM PUBLIC;

-- Ensure all active operational users keep ManageLayout/UseAssistant access cleanly
INSERT INTO auth.role_actions (role_id, action)
SELECT r."Id", a.action
FROM (VALUES
    ('ADMINISTRATIVE OFFICER', ARRAY['UseAssistant']),
    ('GIS EDITOR', ARRAY['UseAssistant', 'ManageLayout']),
    ('GIS REVIEWER', ARRAY['UseAssistant', 'ManageLayout', 'PublishLayout']),
    ('PLANNING SECTOR ENGINEER', ARRAY['UseAssistant', 'ManageLayout']),
    ('BOARD MEMBER', ARRAY['UseAssistant', 'ManageLayout', 'PublishLayout'])
) AS mapping(role_name, actions)
JOIN auth.roles r ON r."NormalizedName" = mapping.role_name
CROSS JOIN LATERAL unnest(mapping.actions) AS a(action)
ON CONFLICT DO NOTHING;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
        GRANT USAGE ON SCHEMA operations, catalog, gis TO hayyiz_api;
        GRANT SELECT ON catalog.entity_aliases TO hayyiz_api;
        GRANT SELECT, INSERT, UPDATE ON operations.assistant_sessions, operations.assistant_messages,
            operations.layout_templates, operations.assistant_exports, operations.assistant_usage_logs,
            operations.portfolio_plans, operations.parcel_followups TO hayyiz_api;
        GRANT DELETE ON operations.assistant_sessions, operations.layout_templates, operations.assistant_exports TO hayyiz_api;
        GRANT USAGE, SELECT ON SEQUENCE operations.assistant_usage_logs_log_id_seq TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION catalog.normalize_ar(text) TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION catalog.resolve_alias(text, text) TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION gis.parcel_health_scores(uuid) TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION gis.assistant_search_parcels(uuid, text, text, text, text, double precision, double precision, double precision, double precision, text, boolean, integer) TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION gis.assistant_compare(uuid, text, text[]) TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION gis.assistant_data_quality_audit(uuid, text, text, integer) TO hayyiz_api;
    END IF;
END $$;
