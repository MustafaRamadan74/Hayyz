DO $$
DECLARE
    fixture uuid := '9403e881-a160-44c8-abf2-49a4b746a902';
    checkpoint bigint;
    new_request uuid;
    user_id uuid;
BEGIN
    SELECT next_source_row, requested_by INTO STRICT checkpoint, user_id
    FROM imports.jobs WHERE job_id=fixture AND status='parsing' AND source_crs='EPSG:22992'
       AND field_mapping='{"name":"parcel_number"}' AND encode(source_content,'hex')='504b030401020304';
    IF checkpoint <> 3 OR
       (SELECT count(*) FROM imports.staged_features WHERE job_id=fixture) <> 2 OR
       (SELECT ST_Area(shape) FROM imports.staged_features WHERE job_id=fixture AND source_row=1) IS DISTINCT FROM 2400::float8 OR
       (SELECT errors->0->>'code' FROM imports.staged_features WHERE job_id=fixture AND source_row=2) IS DISTINCT FROM 'missing_geometry' OR
       NOT EXISTS (SELECT 1 FROM imports.proposed_layer_fields WHERE job_id=fixture AND field_name='parcel_number') THEN
        RAISE EXCEPTION 'Restart did not preserve staging rows or their checkpoint';
    END IF;
    INSERT INTO imports.staged_features (job_id,source_row,source_values,status)
        VALUES (fixture,checkpoint,'{"name":"P-3"}','ready');
    UPDATE imports.jobs SET next_source_row=checkpoint+1, status='preview_ready', updated_at=clock_timestamp()
        WHERE job_id=fixture;
    BEGIN
        INSERT INTO imports.staged_features (job_id,source_row,source_values,status)
            VALUES (fixture,checkpoint,'{"name":"P-3"}','ready');
        RAISE EXCEPTION 'The same staged row was inserted twice';
    EXCEPTION WHEN unique_violation THEN NULL;
    END;
    INSERT INTO review.change_requests (proposer_id,scope_id)
        SELECT user_id,scope_id FROM auth.scopes WHERE code='A' RETURNING request_id INTO STRICT new_request;
    UPDATE imports.jobs SET publish_request_id=new_request,status='submitted' WHERE job_id=fixture;
    BEGIN
        INSERT INTO imports.jobs (requested_by,client_job_id,original_filename,source_content,
                                  target_layer_id,status,publish_request_id)
        VALUES (user_id, gen_random_uuid(),'second.zip',decode('00','hex'),'cp_parcel','submitted',new_request);
        RAISE EXCEPTION 'The same review request was assigned to two jobs';
    EXCEPTION WHEN unique_violation THEN NULL;
    END;
    RAISE NOTICE 'Recovered source bytes, two staged rows, fields, errors, CRS and checkpoint after restart; resumed from row 3.';
END $$;
