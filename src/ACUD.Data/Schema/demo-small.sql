SELECT set_config('hayyiz.seed_feature_id', 'allow', true);

INSERT INTO auth.scopes VALUES
    ('a6100000-0000-4000-8000-000000000001', 'A', 'Demo scope A'),
    ('a6100000-0000-4000-8000-000000000002', 'B', 'Demo scope B')
ON CONFLICT (scope_id) DO NOTHING;

WITH assignment(account_no, scope_no, actions) AS (VALUES
    (1,1,ARRAY['View','Export','UploadDocument','ReadSource','UseAssistant']),
    (1,2,ARRAY['View','Export','UploadDocument','ReadSource','UseAssistant']),
    (3,1,ARRAY['View','Export','ProposeEdit','ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    (3,2,ARRAY['View','Export','ProposeEdit','ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    (5,1,ARRAY['View','Review','PublishLayer','ReadSource','UseAssistant','ManageLayout','PublishLayout']),
    (5,2,ARRAY['View','Review','PublishLayer','ReadSource','UseAssistant','ManageLayout','PublishLayout']),
    (7,1,ARRAY['View','ManageUsers','DecideRemoval']),
    (7,2,ARRAY['View','ManageUsers','DecideRemoval'])
)
INSERT INTO auth.access_grants (user_id,layer_id,scope_id,action,granted_by)
SELECT ('a6000000-0000-4000-8000-00000000000' || account_no)::uuid, layer_id,
       ('a6100000-0000-4000-8000-00000000000' || scope_no)::uuid, action,
       'a6000000-0000-4000-8000-000000000007'
FROM assignment CROSS JOIN catalog.layers CROSS JOIN LATERAL unnest(actions) AS a(action)
WHERE NOT EXISTS (SELECT FROM demo.completed_bundles WHERE bundle_key='city50-v1')
ON CONFLICT DO NOTHING;

WITH fixtures(fixture_id,fixture_key,business_id,parcel,district,project,developer,sheet,status_id,landuse_id,sec_use_id,shape) AS (VALUES
    ('c5100000-0000-4000-8000-000000000001'::uuid,'parcel-a-20', 620, 'MU 20', 'حي المال والأعمال — CBD', 'برج المنطقة المركزية قطعة MU 20', 'شركة طلعت مصطفى القابضة — TMG', 'DEMO-A', 1, 1, 105, ST_MakeEnvelope(686000,811200,686060,811240,22992)),
    ('c5100000-0000-4000-8000-000000000002'::uuid,'parcel-a-21', 621, 'MU 21', 'حي المال والأعمال — CBD', 'كمبوند الحي المركزي قطعة MU 21', 'بالم هيلز للتعمير — Palm Hills', 'DEMO-A', 2, 3, 301, ST_MakeEnvelope(686060,811200,686120,811240,22992)),
    ('c5100000-0000-4000-8000-000000000003'::uuid,'parcel-a-22', 622, 'MU 22', 'الحي الحكومي — Ministries', 'طرح استثماري MU 22 West', NULL, NULL, 4, 41, NULL, ST_MakeEnvelope(686120,811200,686180,811240,22992)),
    ('c5100000-0000-4000-8000-000000000004'::uuid,'parcel-b-20', 720, 'MU 20', 'الحي السكني السابع — R7', 'محطة مرافق MU 20 East', '', NULL, 2, 12, 1218, ST_MakeEnvelope(686340,811200,686400,811240,22992)),
    ('c5100000-0000-4000-8000-000000000005'::uuid,'parcel-a-multi', 623, 'MU 23', 'الحي السكني الثامن — R8', 'مجمع متعدد الأجزاء MU 23', NULL, NULL, 3, 1, 101,
        ST_Collect(ST_MakeEnvelope(686000,811350,686020,811370,22992),ST_MakeEnvelope(686030,811350,686050,811370,22992))),
    ('c5100000-0000-4000-8000-000000000006'::uuid,'parcel-a-hole', 624, 'MU 24', 'محور بن زايد الشمالي — Bin Zayed', 'فناء معماري قطعة MU 24', NULL, NULL, 2, 5, 520,
        ST_Difference(ST_MakeEnvelope(686080,811350,686140,811390,22992),ST_MakeEnvelope(686095,811360,686115,811380,22992)))
), parcels AS (
    INSERT INTO gis.cp_parcel (feature_id,id,parcel_number,district_name,project_name,developer_name,"ID_sheets",status_id,landuse_type_id,specific_landuse_id,total_area,"Shape")
    SELECT fixture_id,business_id,parcel,district,project,developer,sheet,status_id,landuse_id,sec_use_id,round(ST_Area(shape)::numeric,2)::double precision,ST_Multi(shape) FROM fixtures
    ON CONFLICT (feature_id) DO NOTHING
    RETURNING id,feature_id
)
INSERT INTO demo.feature_keys SELECT fixture_key, feature_id FROM fixtures JOIN parcels ON id=business_id
ON CONFLICT DO NOTHING;

WITH shape AS (SELECT ST_Multi(ST_MakeEnvelope(686250,811200,686290,811230,22992)) AS g),
setback AS (INSERT INTO gis.au_setback_area (id,parcel_number,"Shape") SELECT 601,'Demo setback',g FROM shape RETURNING feature_id),
gross AS (INSERT INTO gis.au_gross_land_area (id,parcel_number,"Shape") SELECT 602,'Demo gross land',g FROM shape RETURNING feature_id),
district AS (INSERT INTO gis.au_district_project (id,name,"Shape") SELECT 603,'Demo district project',g FROM shape RETURNING feature_id),
cluster AS (INSERT INTO gis.au_cluster (id,name,"Shape") SELECT 604,'Demo cluster',g FROM shape RETURNING feature_id)
INSERT INTO demo.feature_keys
SELECT 'setback-a',feature_id FROM setback UNION ALL SELECT 'gross-a',feature_id FROM gross
UNION ALL SELECT 'district-a',feature_id FROM district UNION ALL SELECT 'cluster-a',feature_id FROM cluster;

INSERT INTO auth.feature_scopes
SELECT feature_id, (CASE WHEN fixture_key='parcel-b-20' THEN 'a6100000-0000-4000-8000-000000000002'
                  ELSE 'a6100000-0000-4000-8000-000000000001' END)::uuid
FROM demo.feature_keys;

INSERT INTO records.sheets (sheet_id,name,layer_id)
VALUES ('a6200000-0000-4000-8000-000000000001','Demo allocation sheet','cp_parcel');
INSERT INTO records.sheet_rows (sheet_row_id,sheet_id,layer_id,source_row_key,legacy_sheet_id,values_json) VALUES
    ('a6210000-0000-4000-8000-000000000001','a6200000-0000-4000-8000-000000000001','cp_parcel','row-1','DEMO-A','{"reference":"Allocation sample"}'),
    ('a6210000-0000-4000-8000-000000000002','a6200000-0000-4000-8000-000000000001','cp_parcel','row-2','DEMO-A','{"reference":"Multiple candidates"}'),
    ('a6210000-0000-4000-8000-000000000003','a6200000-0000-4000-8000-000000000001','cp_parcel','row-3','DEMO-MISSING','{"reference":"Unmatched sample"}');
INSERT INTO records.feature_sheet_rows (sheet_row_id,layer_id,feature_id,confirmed_by,confirmed_by_user_id)
SELECT 'a6210000-0000-4000-8000-000000000001','cp_parcel',feature_id,'clerk01','a6000000-0000-4000-8000-000000000001'
FROM demo.feature_keys WHERE fixture_key IN ('parcel-a-20','parcel-a-21');

SELECT set_config('hayyiz.actor_id','a6000000-0000-4000-8000-000000000003',true);
INSERT INTO review.change_requests (request_id,proposer_id,scope_id)
SELECT ('a6300000-0000-4000-8000-00000000000'||n)::uuid,
       'a6000000-0000-4000-8000-000000000003','a6100000-0000-4000-8000-000000000001'
FROM generate_series(1,3) n;
WITH proposals(n,fixture_key,proposed_name) AS (VALUES
    (1,'parcel-a-20','Proposed allocation update'), (2,'parcel-a-21','Rejected project description'),
    (3,'parcel-a-hole','Approved courtyard description')
)
INSERT INTO review.change_items (item_id,request_id,layer_id,feature_id,base_version,operation,proposed_values,proposed_shape)
SELECT ('a6310000-0000-4000-8000-00000000000'||n)::uuid, ('a6300000-0000-4000-8000-00000000000'||n)::uuid,
       'cp_parcel',p.feature_id,1,'update',jsonb_build_object('project_name',proposed_name),p."Shape"
FROM proposals JOIN demo.feature_keys USING (fixture_key) JOIN gis.cp_parcel p USING (feature_id);
INSERT INTO review.base_versions (item_id,feature_id,version,values_snapshot,shape_snapshot)
SELECT i.item_id,i.feature_id,i.base_version,to_jsonb(p)-'Shape',p."Shape"
FROM review.change_items i JOIN gis.cp_parcel p USING (feature_id)
WHERE i.request_id IN ('a6300000-0000-4000-8000-000000000001','a6300000-0000-4000-8000-000000000002','a6300000-0000-4000-8000-000000000003');
UPDATE review.change_requests SET status='submitted'
WHERE request_id IN ('a6300000-0000-4000-8000-000000000001','a6300000-0000-4000-8000-000000000002','a6300000-0000-4000-8000-000000000003');
SELECT set_config('hayyiz.actor_id','a6000000-0000-4000-8000-000000000005',true);
UPDATE review.change_requests SET status='rejected',reviewer_id='a6000000-0000-4000-8000-000000000005',
    decided_at=clock_timestamp(),decision_reason='Sample needs the source authorization.'
WHERE request_id='a6300000-0000-4000-8000-000000000002';
UPDATE gis.cp_parcel SET project_name='Approved courtyard description'
WHERE feature_id=(SELECT feature_id FROM demo.feature_keys WHERE fixture_key='parcel-a-hole');
UPDATE gis.feature_registry SET version=version+1
WHERE feature_id=(SELECT feature_id FROM demo.feature_keys WHERE fixture_key='parcel-a-hole');
UPDATE review.change_requests SET status='approved',reviewer_id='a6000000-0000-4000-8000-000000000005',
    decided_at=clock_timestamp()
WHERE request_id='a6300000-0000-4000-8000-000000000003';

INSERT INTO chat.conversations (conversation_id,created_by)
VALUES ('a6400000-0000-4000-8000-000000000001','a6000000-0000-4000-8000-000000000001');
INSERT INTO chat.members (conversation_id,user_id) VALUES
    ('a6400000-0000-4000-8000-000000000001','a6000000-0000-4000-8000-000000000001'),
    ('a6400000-0000-4000-8000-000000000001','a6000000-0000-4000-8000-000000000003');
INSERT INTO chat.direct_pairs (conversation_id,first_user,second_user) VALUES
    ('a6400000-0000-4000-8000-000000000001','a6000000-0000-4000-8000-000000000001','a6000000-0000-4000-8000-000000000003');
INSERT INTO chat.messages (message_id,conversation_id,sender_id,client_message_id,body,reply_to_message_id) VALUES
    ('a6410000-0000-4000-8000-000000000001','a6400000-0000-4000-8000-000000000001','a6000000-0000-4000-8000-000000000001','a6420000-0000-4000-8000-000000000001','مرفق معاينة قطعة MU 20',NULL),
    ('a6410000-0000-4000-8000-000000000002','a6400000-0000-4000-8000-000000000001','a6000000-0000-4000-8000-000000000003','a6420000-0000-4000-8000-000000000002','Received, thanks.','a6410000-0000-4000-8000-000000000001');
