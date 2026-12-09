WITH assignment(user_id, scope_code, actions) AS (VALUES
    ('a6000000-0000-4000-8000-000000000001'::uuid,'A',ARRAY['ReadSource','UseAssistant']),
    ('a6000000-0000-4000-8000-000000000001','B',ARRAY['ReadSource','UseAssistant']),
    ('a6000000-0000-4000-8000-000000000003','A',ARRAY['ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000003','B',ARRAY['ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000005','A',ARRAY['ReadSource','UseAssistant','ManageLayout','PublishLayout']),
    ('a6000000-0000-4000-8000-000000000005','B',ARRAY['ReadSource','UseAssistant','ManageLayout','PublishLayout']),
    ('a6000000-0000-4000-8000-000000000007','A',ARRAY['DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000007','B',ARRAY['DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000009','A',ARRAY['View','UploadPlanningSource','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000009','B',ARRAY['View','UploadPlanningSource','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-00000000000b','A',ARRAY['View','Export','ReadSource','UseAssistant']),
    ('a6000000-0000-4000-8000-00000000000b','B',ARRAY['View','Export','ReadSource','UseAssistant'])
)
INSERT INTO auth.access_grants (user_id,layer_id,scope_id,action,granted_by)
SELECT user_id, l.layer_id, s.scope_id, a.action, 'a6000000-0000-4000-8000-000000000007'
FROM assignment
JOIN auth.scopes s ON s.code=assignment.scope_code
CROSS JOIN catalog.layers l
CROSS JOIN LATERAL unnest(actions) AS a(action)
WHERE l.layer_id IN ('cp_parcel','au_cluster','au_setback_area','au_gross_land_area','au_district_project')
ON CONFLICT DO NOTHING;
