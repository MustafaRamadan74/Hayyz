WITH assignment(account_no, scope_no, actions) AS (VALUES
    (1,1,ARRAY['View','Export','UploadDocument']),
    (2,2,ARRAY['View','Export','UploadDocument']),
    (3,1,ARRAY['View','Export','ProposeEdit']),
    (4,1,ARRAY['View','Export','ProposeEdit']),
    (4,2,ARRAY['View','Export','ProposeEdit']),
    (5,1,ARRAY['View','Review']),
    (6,1,ARRAY['View','Review','PublishLayer']),
    (6,2,ARRAY['View','Review']),
    (7,1,ARRAY['View','ManageUsers']),
    (7,2,ARRAY['View','ManageUsers']),
    (8,1,ARRAY['View','ManageUsers']),
    (8,2,ARRAY['View','ManageUsers'])
)
INSERT INTO auth.access_grants (user_id,layer_id,scope_id,action,granted_by)
SELECT ('a6000000-0000-4000-8000-00000000000' || account_no)::uuid, layer_id,
       ('a6100000-0000-4000-8000-00000000000' || scope_no)::uuid, action,
       'a6000000-0000-4000-8000-000000000007'
FROM assignment CROSS JOIN catalog.layers CROSS JOIN LATERAL unnest(actions) AS a(action)
ON CONFLICT DO NOTHING;
