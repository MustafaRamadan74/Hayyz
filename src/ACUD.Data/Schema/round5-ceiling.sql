-- Round 5 Ceiling Fix: Expose Editor UploadDocument and Board Member ManageLayout/PublishLayout/ReadSource in auth.role_actions & auth.access_grants.

INSERT INTO auth.role_actions (role_id, action)
SELECT r."Id", a.action
FROM (VALUES
    ('GIS EDITOR', ARRAY['UploadDocument']),
    ('BOARD MEMBER', ARRAY['ManageLayout', 'PublishLayout', 'ReadSource'])
) AS ceiling(role_name, actions)
JOIN auth.roles r ON r."NormalizedName" = ceiling.role_name
CROSS JOIN LATERAL unnest(ceiling.actions) AS a(action)
ON CONFLICT DO NOTHING;

WITH target_grants(user_id, actions) AS (VALUES
    ('a6000000-0000-4000-8000-000000000003'::uuid, ARRAY['UploadDocument']),
    ('a6000000-0000-4000-8000-00000000000b'::uuid, ARRAY['ManageLayout', 'PublishLayout', 'ReadSource'])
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
