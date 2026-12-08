WITH assignment(user_id, scope_code, actions) AS (VALUES
    ('a6000000-0000-4000-8000-000000000003'::uuid,'A',ARRAY['ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000004','A',ARRAY['ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000004','B',ARRAY['ClaimTask','ReadSource','UseAssistant','ManageLayout']),
    ('a6000000-0000-4000-8000-000000000005','A',ARRAY['PublishLayout']),
    ('a6000000-0000-4000-8000-000000000007','A',ARRAY['DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000007','B',ARRAY['DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000008','A',ARRAY['DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000008','B',ARRAY['DecideRemoval']),
    ('a6000000-0000-4000-8000-000000000009','A',ARRAY['View','UploadPlanningSource']),
    ('a6000000-0000-4000-8000-00000000000a','B',ARRAY['View','UploadPlanningSource']),
    ('a6000000-0000-4000-8000-00000000000b','A',ARRAY['View']),
    ('a6000000-0000-4000-8000-00000000000c','B',ARRAY['View'])
)
INSERT INTO auth.access_grants (user_id,layer_id,scope_id,action,granted_by)
SELECT user_id, l.layer_id, s.scope_id, a.action, 'a6000000-0000-4000-8000-000000000007'
FROM assignment
JOIN auth.scopes s ON s.code=assignment.scope_code
CROSS JOIN catalog.layers l
CROSS JOIN LATERAL unnest(actions) AS a(action)
WHERE l.layer_id IN ('cp_parcel','au_cluster','au_setback_area','au_gross_land_area','au_district_project')
ON CONFLICT DO NOTHING;
