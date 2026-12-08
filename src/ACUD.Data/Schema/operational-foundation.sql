INSERT INTO auth.roles ("Id", "Name", "NormalizedName") VALUES
    ('6ceaa385-c6aa-4ed4-90b9-7c906d261005', 'Planning Sector Engineer', 'PLANNING SECTOR ENGINEER'),
    ('6ceaa385-c6aa-4ed4-90b9-7c906d261006', 'Board Member', 'BOARD MEMBER');

INSERT INTO auth.actions VALUES ('UploadPlanningSource'), ('ReadSource'), ('ClaimTask'),
    ('DecideRemoval'), ('UseAssistant'), ('ManageLayout'), ('PublishLayout');

CREATE TABLE auth.role_actions (
    role_id uuid NOT NULL REFERENCES auth.roles ("Id"),
    action text NOT NULL REFERENCES auth.actions,
    PRIMARY KEY (role_id, action)
);

INSERT INTO auth.role_actions (role_id, action)
SELECT r."Id", allowed.action
FROM (VALUES
    ('ADMINISTRATIVE OFFICER', ARRAY['View','Export','UploadDocument','ReadSource','UseAssistant']),
    ('GIS EDITOR', ARRAY['View','Export','ProposeEdit','ReadSource','ClaimTask','UseAssistant','ManageLayout']),
    ('GIS REVIEWER', ARRAY['View','Review','PublishLayer','ReadSource','UseAssistant','ManageLayout','PublishLayout']),
    ('SYSTEM ADMINISTRATOR', ARRAY['View','ManageUsers','DecideRemoval']),
    ('PLANNING SECTOR ENGINEER', ARRAY['View','UploadPlanningSource','ReadSource','UseAssistant','ManageLayout']),
    ('BOARD MEMBER', ARRAY['View','Export','UseAssistant'])
) AS mapping(role_name, actions)
JOIN auth.roles r ON r."NormalizedName"=mapping.role_name
CROSS JOIN LATERAL unnest(mapping.actions) AS allowed(action);

CREATE OR REPLACE VIEW auth.effective_grants AS
SELECT g.user_id, g.layer_id, g.scope_id, g.action
FROM auth.access_grants g
JOIN auth.users u ON u."Id"=g.user_id AND u."IsActive"
WHERE EXISTS (
    SELECT FROM auth.user_roles membership
    JOIN auth.role_actions ceiling ON ceiling.role_id=membership."RoleId" AND ceiling.action=g.action
    WHERE membership."UserId"=g.user_id
);

-- Existing feature files preserve their prior access for users with a legacy workspace.
CREATE FUNCTION docs.can_read_legacy_feature_file(feature uuid, actor uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT docs.feature_has_grant(feature, actor, 'View') AND (
        docs.feature_has_grant(feature, actor, 'ReadSource') OR EXISTS (
            SELECT FROM auth.user_roles member JOIN auth.roles r ON r."Id"=member."RoleId"
            WHERE member."UserId"=actor AND r."NormalizedName" IN
                ('ADMINISTRATIVE OFFICER','GIS EDITOR','GIS REVIEWER','SYSTEM ADMINISTRATOR')
        )
    );
$$;
REVOKE ALL ON FUNCTION docs.can_read_legacy_feature_file(uuid, uuid) FROM PUBLIC;

CREATE SCHEMA operations;
REVOKE ALL ON SCHEMA operations FROM PUBLIC;

CREATE TABLE operations.tickets (
    ticket_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    ticket_no bigint GENERATED ALWAYS AS IDENTITY UNIQUE,
    previous_ticket_id uuid REFERENCES operations.tickets,
    source_type text NOT NULL CHECK (source_type IN ('planning', 'feature_document')),
    layer_id text NOT NULL REFERENCES catalog.layers,
    title text NOT NULL CHECK (length(btrim(title)) BETWEEN 1 AND 240),
    reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 4000),
    created_by uuid NOT NULL REFERENCES auth.users ("Id"),
    opened_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    status text NOT NULL DEFAULT 'Incoming' CHECK (status IN
        ('Incoming','Assigned','InProgress','AwaitingReview','Returned','AwaitingRemoval','Approved','Closed')),
    revision integer NOT NULL DEFAULT 1 CHECK (revision > 0),
    UNIQUE (ticket_id, layer_id)
);
CREATE INDEX tickets_queue ON operations.tickets (layer_id, status, opened_at);
CREATE INDEX tickets_submitter ON operations.tickets (created_by, opened_at DESC);
CREATE INDEX tickets_predecessor ON operations.tickets (previous_ticket_id) WHERE previous_ticket_id IS NOT NULL;

CREATE TABLE operations.ticket_scopes (
    ticket_id uuid NOT NULL REFERENCES operations.tickets,
    scope_id uuid NOT NULL REFERENCES auth.scopes,
    PRIMARY KEY (ticket_id, scope_id)
);
CREATE INDEX ticket_scopes_queue ON operations.ticket_scopes (scope_id, ticket_id);

CREATE TABLE operations.ticket_features (
    ticket_id uuid NOT NULL REFERENCES operations.tickets,
    feature_id uuid NOT NULL REFERENCES gis.feature_registry,
    PRIMARY KEY (ticket_id, feature_id)
);
CREATE INDEX ticket_features_card ON operations.ticket_features (feature_id, ticket_id);

CREATE TABLE operations.ticket_areas (
    ticket_id uuid PRIMARY KEY REFERENCES operations.tickets,
    area public.geometry(MultiPolygon, 22992) NOT NULL,
    CHECK (NOT public.ST_IsEmpty(area) AND public.ST_IsValid(area))
);

CREATE TABLE operations.ticket_sources (
    ticket_id uuid NOT NULL REFERENCES operations.tickets,
    document_id uuid NOT NULL,
    version_no integer NOT NULL,
    PRIMARY KEY (ticket_id, document_id, version_no),
    UNIQUE (document_id, version_no),
    FOREIGN KEY (document_id, version_no) REFERENCES docs.document_versions
);
CREATE TABLE operations.ticket_proposals (
    ticket_id uuid NOT NULL REFERENCES operations.tickets,
    request_id uuid NOT NULL REFERENCES review.change_requests,
    PRIMARY KEY (ticket_id, request_id),
    UNIQUE (request_id)
);
CREATE TABLE operations.proposal_sources (
    ticket_id uuid NOT NULL,
    request_id uuid NOT NULL,
    document_id uuid NOT NULL,
    version_no integer NOT NULL,
    PRIMARY KEY (request_id, document_id, version_no),
    FOREIGN KEY (ticket_id, request_id) REFERENCES operations.ticket_proposals,
    FOREIGN KEY (ticket_id, document_id, version_no) REFERENCES operations.ticket_sources
);

CREATE TABLE operations.tasks (
    task_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    ticket_id uuid NOT NULL REFERENCES operations.tickets,
    stage text NOT NULL CHECK (stage IN ('Edit','Review','Removal')),
    assigned_to uuid REFERENCES auth.users ("Id"),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    assigned_at timestamptz,
    completed_at timestamptz,
    CHECK ((assigned_at IS NULL) = (assigned_to IS NULL))
);
CREATE UNIQUE INDEX tasks_one_open ON operations.tasks (ticket_id) WHERE completed_at IS NULL;
CREATE INDEX tasks_assignee ON operations.tasks (assigned_to, created_at) WHERE completed_at IS NULL;

CREATE TABLE operations.events (
    event_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ticket_id uuid NOT NULL REFERENCES operations.tickets,
    action text NOT NULL CHECK (length(btrim(action)) > 0),
    operation_id uuid NOT NULL,
    actor_id uuid NOT NULL REFERENCES auth.users ("Id"),
    actor_name text NOT NULL,
    happened_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    details jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(details)='object')
);
CREATE INDEX events_history ON operations.events (ticket_id, event_id);
CREATE TABLE operations.notifications (
    event_id bigint NOT NULL REFERENCES operations.events,
    recipient_id uuid NOT NULL REFERENCES auth.users ("Id"),
    read_at timestamptz,
    PRIMARY KEY (recipient_id, event_id)
);
CREATE INDEX notifications_unread ON operations.notifications (recipient_id, event_id DESC) WHERE read_at IS NULL;

CREATE FUNCTION operations.attribute_event() RETURNS trigger LANGUAGE plpgsql
SET search_path = pg_catalog, pg_temp
AS $$
BEGIN
    NEW.actor_id := nullif(current_setting('hayyiz.actor_id', true), '')::uuid;
    SELECT u."UserName" INTO STRICT NEW.actor_name
    FROM auth.users u WHERE u."Id"=NEW.actor_id AND u."IsActive";
    NEW.happened_at := clock_timestamp();
    RETURN NEW;
END;
$$;
CREATE TRIGGER attribute_operation_event BEFORE INSERT ON operations.events
    FOR EACH ROW EXECUTE FUNCTION operations.attribute_event();

CREATE TABLE operations.intake_requests (
    actor_id uuid NOT NULL REFERENCES auth.users ("Id"),
    upload_key uuid NOT NULL,
    request_hash bytea NOT NULL CHECK (octet_length(request_hash)=32),
    ticket_id uuid NOT NULL,
    document_id uuid NOT NULL,
    version_no integer NOT NULL,
    PRIMARY KEY (actor_id, upload_key),
    FOREIGN KEY (ticket_id, document_id, version_no) REFERENCES operations.ticket_sources
);

CREATE TABLE docs.mirror_roots (
    root_id text PRIMARY KEY CHECK (root_id ~ '^[a-z][a-z0-9-]{0,62}$'),
    storage_mode text NOT NULL CHECK (storage_mode IN ('FileSystem', 'ObjectStorage')),
    label text NOT NULL CHECK (length(btrim(label)) > 0),
    enabled boolean NOT NULL DEFAULT true
);
CREATE TABLE docs.mirror_destinations (
    scope_id uuid NOT NULL REFERENCES auth.scopes,
    root_id text NOT NULL REFERENCES docs.mirror_roots,
    user_id uuid REFERENCES auth.users ("Id"),
    preferred boolean NOT NULL DEFAULT false,
    UNIQUE NULLS NOT DISTINCT (scope_id, root_id, user_id)
);
CREATE UNIQUE INDEX mirror_preferred ON docs.mirror_destinations (scope_id, user_id) NULLS NOT DISTINCT WHERE preferred;
CREATE TABLE docs.mirror_folder_names (
    user_id uuid PRIMARY KEY REFERENCES auth.users ("Id"),
    folder_name text NOT NULL UNIQUE CHECK (length(folder_name) BETWEEN 1 AND 120)
);
CREATE TABLE docs.mirror_document_names (
    document_id uuid PRIMARY KEY REFERENCES docs.documents,
    folder_name text NOT NULL UNIQUE CHECK (length(folder_name) BETWEEN 1 AND 160)
);
CREATE TABLE docs.share_copies (
    document_id uuid NOT NULL,
    version_no integer NOT NULL,
    root_id text NOT NULL REFERENCES docs.mirror_roots,
    relative_path text NOT NULL CHECK (
        length(relative_path) BETWEEN 1 AND 800
        AND relative_path NOT LIKE '/%' AND position(chr(92) IN relative_path)=0
        AND relative_path !~ '(^|/)\.{1,2}(/|$)'
    ),
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN
        ('Pending','Retrying','NeedsAttention','Conflict','Verified','Missing','Changed')),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    next_attempt_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    lease_token uuid,
    lease_until timestamptz,
    last_checked_at timestamptz,
    verified_at timestamptz,
    verified_hash bytea CHECK (octet_length(verified_hash)=32),
    last_error text,
    CHECK ((lease_token IS NULL) = (lease_until IS NULL)),
    CHECK (status <> 'Verified' OR (verified_at IS NOT NULL AND verified_hash IS NOT NULL)),
    PRIMARY KEY (document_id, version_no, root_id),
    UNIQUE (root_id, relative_path),
    FOREIGN KEY (document_id, version_no) REFERENCES docs.document_versions
);
CREATE INDEX share_copies_work ON docs.share_copies (next_attempt_at, root_id)
    WHERE status IN ('Pending','Retrying');

DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT EXECUTE ON FUNCTION docs.can_read_legacy_feature_file(uuid, uuid) TO hayyiz_api;
    END IF;
END $$;
