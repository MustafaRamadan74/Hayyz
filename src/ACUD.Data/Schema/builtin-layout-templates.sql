ALTER TABLE operations.layout_templates ALTER COLUMN created_by DROP NOT NULL;

UPDATE operations.layout_templates
SET background_bytes = decode('89504e470d0a1a0a0000000d4948445200000001000000010802000000907753de0000000c49444154789c63f8ffff3f0005fe02fe0def46b80000000049454e44ae426082', 'hex')
WHERE mime_type = 'image/png'
  AND background_bytes = decode('89504e470d0a1a0a0000000d4948445200000001000000010802000000907753de0000000c49444154789c63f8ffff3f0005fe02fea7d655a70000000049454e44ae426082', 'hex');

WITH seed_png AS (
    SELECT decode('89504e470d0a1a0a0000000d4948445200000001000000010802000000907753de0000000c49444154789c63f8ffff3f0005fe02fe0def46b80000000049454e44ae426082', 'hex') AS px
)
INSERT INTO operations.layout_templates (name, orientation, background_bytes, mime_type, width_px, height_px, slots_json, created_by, is_active)
SELECT v.name, v.orientation, seed_png.px, 'image/png', v.w, v.h, v.slots::jsonb, NULL, true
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
ON CONFLICT (name) DO NOTHING;
