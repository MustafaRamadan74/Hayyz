BEGIN;
INSERT INTO imports.jobs (job_id, requested_by, client_job_id, original_filename, source_content,
                          target_layer_id, field_mapping, source_crs, status, next_source_row)
SELECT '9403e881-a160-44c8-abf2-49a4b746a902', "Id", '9403e881-a160-44c8-abf2-49a4b746a913',
       'restart-fixture.zip', decode('504b030401020304', 'hex'), 'cp_parcel',
       '{"name":"parcel_number"}', 'EPSG:22992', 'parsing', 3
FROM auth.users WHERE "UserName" = 'fixture-proposer';
INSERT INTO imports.proposed_layer_fields VALUES
    ('9403e881-a160-44c8-abf2-49a4b746a902', 1, 'parcel_number', 'text', true);
INSERT INTO imports.staged_features
    (job_id, source_row, source_key, source_values, mapped_values, shape, status, errors)
VALUES
    ('9403e881-a160-44c8-abf2-49a4b746a902', 1, 'source-1', '{"name":"P-1"}',
     '{"parcel_number":"P-1"}', ST_Multi(ST_MakeEnvelope(650000,750000,650060,750040,22992)), 'ready', '[]'),
    ('9403e881-a160-44c8-abf2-49a4b746a902', 2, 'source-2', '{"name":""}',
     NULL, NULL, 'rejected', '[{"code":"missing_geometry"}]');
COMMIT;
