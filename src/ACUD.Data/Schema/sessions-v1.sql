CREATE TABLE auth.sessions (
    token_digest bytea PRIMARY KEY CHECK (octet_length(token_digest) = 32),
    user_id uuid NOT NULL REFERENCES auth.users ("Id") ON DELETE CASCADE,
    security_stamp text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    expires_at timestamptz NOT NULL CHECK (expires_at > created_at)
);
CREATE INDEX ON auth.sessions (user_id, expires_at);

CREATE VIEW auth.effective_grants AS
SELECT g.user_id, g.layer_id, g.scope_id, g.action
FROM auth.access_grants g
JOIN auth.users u ON u."Id"=g.user_id AND u."IsActive"
WHERE EXISTS (
    SELECT 1 FROM auth.user_roles member
    JOIN auth.roles role ON role."Id"=member."RoleId"
    WHERE member."UserId"=g.user_id AND (
        (role."NormalizedName"='ADMINISTRATIVE OFFICER' AND g.action IN ('View','Export','UploadDocument')) OR
        (role."NormalizedName"='GIS EDITOR' AND g.action IN ('View','Export','ProposeEdit')) OR
        (role."NormalizedName"='GIS REVIEWER' AND g.action IN ('View','Review','PublishLayer')) OR
        (role."NormalizedName"='SYSTEM ADMINISTRATOR' AND g.action IN ('View','ManageUsers'))
    )
);

CREATE OR REPLACE FUNCTION docs.feature_has_grant(feature uuid, actor uuid, action_name text) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT 1 FROM gis.feature_registry f JOIN auth.feature_scopes s USING (feature_id)
        JOIN auth.effective_grants g ON g.scope_id=s.scope_id AND g.layer_id=f.layer_id
        WHERE f.feature_id=feature AND g.user_id=actor AND g.action=action_name
    );
$$;

CREATE FUNCTION audit.account_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    actor uuid := NULLIF(current_setting('hayyiz.actor_id', true), '')::uuid;
BEGIN
    IF TG_OP = 'INSERT' THEN
        -- Demo provisioning also creates accounts through Identity, before its first audit actor exists.
        IF actor IS NOT NULL THEN
            INSERT INTO audit.events (actor_id,entity,action,after_values)
            VALUES (actor,'auth.users','create',jsonb_build_object('id',NEW."Id",'active',NEW."IsActive"));
        END IF;
    ELSIF OLD."IsActive" IS DISTINCT FROM NEW."IsActive" OR
          (actor IS NOT NULL AND OLD."PasswordHash" IS DISTINCT FROM NEW."PasswordHash") THEN
        INSERT INTO audit.events (actor_id,entity,action,before_values,after_values)
        VALUES (actor,'auth.users',
                CASE WHEN OLD."IsActive" IS DISTINCT FROM NEW."IsActive" THEN 'set_active' ELSE 'password_changed' END,
                jsonb_build_object('id',OLD."Id",'active',OLD."IsActive"),
                jsonb_build_object('id',NEW."Id",'active',NEW."IsActive"));
    END IF;
    RETURN NULL;
END $$;
CREATE TRIGGER audit_account_state AFTER INSERT OR UPDATE OF "IsActive","PasswordHash" ON auth.users
FOR EACH ROW EXECUTE FUNCTION audit.account_state();

DO $$
BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT USAGE ON SCHEMA auth,catalog,gis,docs,audit TO hayyiz_api;
        GRANT SELECT, INSERT, UPDATE ON auth.users TO hayyiz_api;
        GRANT SELECT ON auth.roles, auth.user_claims, auth.user_logins, auth.user_tokens,
            auth.scopes, auth.actions, auth.effective_grants, catalog.layers,
            gis.feature_registry, auth.feature_scopes TO hayyiz_api;
        GRANT SELECT, INSERT, DELETE ON auth.user_roles, auth.access_grants, auth.sessions TO hayyiz_api;
        GRANT INSERT ON audit.events TO hayyiz_api;
        GRANT USAGE ON SEQUENCE audit.events_event_id_seq TO hayyiz_api;
    END IF;
END $$;
