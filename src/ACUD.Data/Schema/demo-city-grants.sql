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
ON CONFLICT DO NOTHING;
