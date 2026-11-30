BEGIN;
DO $$
DECLARE
    source_id integer;
    first_id uuid;
    second_id uuid;
    other_id uuid;
    sheet uuid;
    row_one uuid;
    row_two uuid;
    row_missing uuid;
BEGIN
    IF (SELECT count(*) FROM catalog.layers) <> 5
       OR (SELECT count(*) FROM catalog.layer_fields) <> 183
       OR (SELECT count(*) FROM gis.feature_registry) <> 2
       OR (SELECT count(*) FROM gis.source_feature_keys) <> 2 THEN
        RAISE EXCEPTION 'Catalog or baseline identity count is incorrect';
    END IF;
    INSERT INTO gis.cp_parcel (id, "ID_sheets") VALUES (91, 'SH-A')
        RETURNING "OBJECTID", feature_id INTO source_id, first_id;
    INSERT INTO gis.cp_parcel (id, "ID_sheets") VALUES (92, 'SH-A')
        RETURNING feature_id INTO second_id;
    INSERT INTO gis.au_gross_land_area ("OBJECTID") VALUES (source_id)
        RETURNING feature_id INTO other_id;
    IF first_id = other_id THEN RAISE EXCEPTION 'Different layers share an identity'; END IF;
    INSERT INTO records.sheets (name, layer_id) VALUES ('Fixture', 'cp_parcel') RETURNING sheet_id INTO sheet;
    INSERT INTO records.sheet_rows (sheet_id, layer_id, source_row_key, legacy_sheet_id)
        VALUES (sheet, 'cp_parcel', 'line 1', 'SH-A') RETURNING sheet_row_id INTO row_one;
    INSERT INTO records.sheet_rows (sheet_id, layer_id, source_row_key, legacy_sheet_id)
        VALUES (sheet, 'cp_parcel', 'line 2', 'SH-A') RETURNING sheet_row_id INTO row_two;
    INSERT INTO records.sheet_rows (sheet_id, layer_id, source_row_key, legacy_sheet_id)
        VALUES (sheet, 'cp_parcel', 'line 3', 'MISSING') RETURNING sheet_row_id INTO row_missing;
    IF (SELECT status FROM records.sheet_match_review WHERE sheet_row_id = row_one) IS DISTINCT FROM 'ambiguous'
       OR (SELECT cardinality(candidate_feature_ids) FROM records.sheet_match_review WHERE sheet_row_id = row_one) <> 2
       OR (SELECT status FROM records.sheet_match_review WHERE sheet_row_id = row_missing) IS DISTINCT FROM 'unmatched' THEN
        RAISE EXCEPTION 'Reconciliation did not classify the rows';
    END IF;
    INSERT INTO records.feature_sheet_rows (sheet_row_id, layer_id, feature_id, confirmed_by) VALUES
        (row_one, 'cp_parcel', first_id, 'test reviewer'),
        (row_one, 'cp_parcel', second_id, 'test reviewer'),
        (row_two, 'cp_parcel', first_id, 'test reviewer');
    BEGIN
        INSERT INTO records.feature_sheet_rows (sheet_row_id, layer_id, feature_id, confirmed_by)
            VALUES (row_two, 'cp_parcel', gen_random_uuid(), 'test reviewer');
        RAISE EXCEPTION 'Missing feature accepted';
    EXCEPTION WHEN foreign_key_violation THEN NULL;
    END;
    BEGIN
        INSERT INTO records.feature_sheet_rows (sheet_row_id, layer_id, feature_id, confirmed_by)
            VALUES (row_two, 'cp_parcel', other_id, 'test reviewer');
        RAISE EXCEPTION 'Wrong layer accepted';
    EXCEPTION WHEN foreign_key_violation THEN NULL;
    END;
    IF (SELECT count(*) FROM records.feature_sheet_rows WHERE sheet_row_id = row_one) <> 2
       OR (SELECT count(*) FROM records.feature_sheet_rows WHERE feature_id = first_id) <> 2
       OR (SELECT "ID_sheets" FROM gis.cp_parcel WHERE feature_id = first_id) IS DISTINCT FROM 'SH-A'
       OR (SELECT id FROM gis.cp_parcel WHERE feature_id = first_id) IS DISTINCT FROM 91 THEN
        RAISE EXCEPTION 'Linking changed source values or lost an association';
    END IF;
END $$;
ROLLBACK;
