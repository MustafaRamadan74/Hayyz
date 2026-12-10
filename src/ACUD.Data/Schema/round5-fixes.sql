-- Round 5: Role Grants for Editor (UploadDocument) and Board Member (ManageLayout, PublishLayout).

WITH target_grants(user_id, actions) AS (VALUES
    ('a6000000-0000-4000-8000-000000000003'::uuid, ARRAY['UploadDocument']),
    ('a6000000-0000-4000-8000-00000000000b'::uuid, ARRAY['ManageLayout', 'PublishLayout'])
)
INSERT INTO auth.access_grants (user_id, layer_id, scope_id, action, granted_by)
SELECT
    u."Id",
    l.layer_id,
    s.scope_id,
    a.action,
    'a6000000-0000-4000-8000-000000000007'::uuid
FROM target_grants tg
JOIN auth.users u ON u."Id" = tg.user_id AND u."IsActive" = true
JOIN auth.users admin_user ON admin_user."Id" = 'a6000000-0000-4000-8000-000000000007'::uuid
CROSS JOIN catalog.layers l
JOIN auth.scopes s ON s.code IN ('A', 'B')
CROSS JOIN LATERAL unnest(tg.actions) AS a(action)
ON CONFLICT DO NOTHING;
