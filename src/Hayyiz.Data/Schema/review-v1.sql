CREATE SCHEMA review;
CREATE SCHEMA audit;

INSERT INTO auth.roles ("Id", "Name", "NormalizedName") VALUES
    ('6ceaa385-c6aa-4ed4-90b9-7c906d261001', 'Administrative Officer', 'ADMINISTRATIVE OFFICER'),
    ('6ceaa385-c6aa-4ed4-90b9-7c906d261002', 'GIS Editor', 'GIS EDITOR'),
    ('6ceaa385-c6aa-4ed4-90b9-7c906d261003', 'GIS Reviewer', 'GIS REVIEWER'),
    ('6ceaa385-c6aa-4ed4-90b9-7c906d261004', 'System Administrator', 'SYSTEM ADMINISTRATOR');

CREATE TABLE auth.scopes (
    scope_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    code text NOT NULL UNIQUE,
    label text NOT NULL
);
CREATE TABLE auth.actions (action text PRIMARY KEY);
INSERT INTO auth.actions VALUES
    ('View'), ('Export'), ('UploadDocument'), ('ProposeEdit'), ('Review'), ('PublishLayer'), ('ManageUsers');
CREATE TABLE auth.access_grants (
    user_id uuid NOT NULL REFERENCES auth.users ("Id"),
    layer_id text NOT NULL REFERENCES catalog.layers,
    scope_id uuid NOT NULL REFERENCES auth.scopes,
    action text NOT NULL REFERENCES auth.actions,
    granted_by uuid NOT NULL REFERENCES auth.users ("Id"),
    granted_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (user_id, layer_id, scope_id, action)
);
CREATE INDEX ON auth.access_grants (scope_id, layer_id, action, user_id);
CREATE TABLE auth.feature_scopes (
    feature_id uuid NOT NULL REFERENCES gis.feature_registry,
    scope_id uuid NOT NULL REFERENCES auth.scopes,
    PRIMARY KEY (feature_id, scope_id)
);
CREATE INDEX ON auth.feature_scopes (scope_id, feature_id);

ALTER TABLE records.feature_sheet_rows ADD COLUMN confirmed_by_user_id uuid REFERENCES auth.users ("Id");

CREATE TABLE review.change_requests (
    request_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    proposer_id uuid NOT NULL REFERENCES auth.users ("Id"),
    scope_id uuid NOT NULL REFERENCES auth.scopes,
    status text NOT NULL DEFAULT 'draft' CHECK (status IN ('draft', 'submitted', 'approved', 'rejected')),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    reviewer_id uuid REFERENCES auth.users ("Id"),
    decided_at timestamptz,
    decision_reason text,
    CHECK (reviewer_id IS DISTINCT FROM proposer_id),
    CHECK ((status IN ('approved', 'rejected')) = (reviewer_id IS NOT NULL AND decided_at IS NOT NULL)),
    CHECK (status <> 'rejected' OR NULLIF(btrim(decision_reason), '') IS NOT NULL)
);
CREATE INDEX ON review.change_requests (scope_id, status, created_at);
CREATE INDEX ON review.change_requests (proposer_id, created_at);
CREATE TABLE review.change_items (
    item_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    request_id uuid NOT NULL REFERENCES review.change_requests,
    layer_id text NOT NULL REFERENCES catalog.layers,
    feature_id uuid,
    base_version bigint CHECK (base_version > 0),
    operation text NOT NULL CHECK (operation IN ('create', 'update', 'archive', 'split', 'merge')),
    proposed_values jsonb NOT NULL CHECK (jsonb_typeof(proposed_values) = 'object'),
    proposed_shape geometry(MultiPolygon,22992),
    FOREIGN KEY (layer_id, feature_id) REFERENCES gis.feature_registry (layer_id, feature_id),
    UNIQUE (request_id, feature_id),
    UNIQUE (item_id, feature_id, base_version),
    CHECK ((feature_id IS NULL) = (base_version IS NULL)),
    CHECK ((operation = 'create') = (feature_id IS NULL))
);
CREATE INDEX ON review.change_items (feature_id) WHERE feature_id IS NOT NULL;
CREATE TABLE review.base_versions (
    item_id uuid PRIMARY KEY,
    feature_id uuid NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    values_snapshot jsonb NOT NULL CHECK (jsonb_typeof(values_snapshot) = 'object'),
    shape_snapshot geometry(MultiPolygon,22992),
    FOREIGN KEY (item_id, feature_id, version) REFERENCES review.change_items (item_id, feature_id, base_version)
);
CREATE TABLE review.feature_lineage (
    request_id uuid NOT NULL REFERENCES review.change_requests,
    parent_feature_id uuid NOT NULL REFERENCES gis.feature_registry,
    child_feature_id uuid NOT NULL REFERENCES gis.feature_registry,
    PRIMARY KEY (request_id, parent_feature_id, child_feature_id),
    CHECK (parent_feature_id <> child_feature_id)
);
CREATE INDEX ON review.feature_lineage (parent_feature_id);
CREATE INDEX ON review.feature_lineage (child_feature_id);

CREATE TABLE audit.events (
    event_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    occurred_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    actor_id uuid REFERENCES auth.users ("Id"),
    actor_label text,
    entity text NOT NULL,
    action text NOT NULL,
    before_values jsonb,
    after_values jsonb,
    CHECK (before_values IS NOT NULL OR after_values IS NOT NULL)
);
CREATE INDEX ON audit.events (entity, occurred_at, event_id);
CREATE INDEX ON audit.events (actor_id, occurred_at);

CREATE FUNCTION audit.record_row_change() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    previous jsonb;
    current_row jsonb;
    actor uuid := NULLIF(current_setting('hayyiz.actor_id', true), '')::uuid;
    actor_label text;
BEGIN
    IF TG_OP <> 'INSERT' THEN previous := to_jsonb(OLD); END IF;
    IF TG_OP <> 'DELETE' THEN current_row := to_jsonb(NEW); END IF;
    IF previous IS NOT DISTINCT FROM current_row THEN RETURN NULL; END IF;
    IF actor IS NULL AND TG_OP = 'INSERT' THEN
        actor := COALESCE(current_row->>'granted_by', current_row->>'confirmed_by_user_id', current_row->>'proposer_id')::uuid;
        actor_label := current_row->>'confirmed_by';
    END IF;
    IF actor IS NULL AND actor_label IS NULL THEN
        RAISE EXCEPTION 'An audit actor is required for %.%', TG_TABLE_SCHEMA, TG_TABLE_NAME;
    END IF;
    INSERT INTO audit.events (actor_id, actor_label, entity, action, before_values, after_values)
    VALUES (actor, actor_label, TG_TABLE_SCHEMA || '.' || TG_TABLE_NAME, TG_OP, previous, current_row);
    RETURN NULL;
END $$;

CREATE TRIGGER audit_access_grants AFTER INSERT OR UPDATE OR DELETE ON auth.access_grants
FOR EACH ROW EXECUTE FUNCTION audit.record_row_change();
CREATE TRIGGER audit_user_roles AFTER INSERT OR UPDATE OR DELETE ON auth.user_roles
FOR EACH ROW EXECUTE FUNCTION audit.record_row_change();
CREATE TRIGGER audit_feature_scopes AFTER INSERT OR UPDATE OR DELETE ON auth.feature_scopes
FOR EACH ROW EXECUTE FUNCTION audit.record_row_change();
CREATE TRIGGER audit_sheet_links AFTER INSERT OR UPDATE OR DELETE ON records.feature_sheet_rows
FOR EACH ROW EXECUTE FUNCTION audit.record_row_change();
CREATE TRIGGER audit_feature_version AFTER UPDATE OF version, archived ON gis.feature_registry
FOR EACH ROW EXECUTE FUNCTION audit.record_row_change();
CREATE TRIGGER audit_request_status AFTER INSERT OR UPDATE OF status ON review.change_requests
FOR EACH ROW EXECUTE FUNCTION audit.record_row_change();
CREATE TRIGGER audit_lineage AFTER INSERT OR UPDATE OR DELETE ON review.feature_lineage
FOR EACH ROW EXECUTE FUNCTION audit.record_row_change();

CREATE FUNCTION review.guard_draft_changes() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    parent_request uuid;
    request_status text;
BEGIN
    IF TG_TABLE_NAME = 'base_versions' THEN
        IF TG_OP = 'UPDATE' AND NEW.item_id <> OLD.item_id THEN
            RAISE EXCEPTION 'Base version cannot move between items' USING ERRCODE = '23514';
        END IF;
        SELECT request_id INTO parent_request FROM review.change_items
        WHERE item_id = CASE WHEN TG_OP = 'DELETE' THEN OLD.item_id ELSE NEW.item_id END;
    ELSE
        IF TG_OP = 'UPDATE' AND NEW.request_id <> OLD.request_id THEN
            RAISE EXCEPTION 'Change item cannot move between requests' USING ERRCODE = '23514';
        END IF;
        parent_request := CASE WHEN TG_OP = 'DELETE' THEN OLD.request_id ELSE NEW.request_id END;
    END IF;
    SELECT status INTO request_status FROM review.change_requests
    WHERE request_id = parent_request FOR UPDATE;
    IF request_status IS DISTINCT FROM 'draft' THEN
        RAISE EXCEPTION 'Submitted items and snapshots are immutable' USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER guard_change_items BEFORE INSERT OR UPDATE OR DELETE ON review.change_items
FOR EACH ROW EXECUTE FUNCTION review.guard_draft_changes();
CREATE TRIGGER guard_base_versions BEFORE INSERT OR UPDATE OR DELETE ON review.base_versions
FOR EACH ROW EXECUTE FUNCTION review.guard_draft_changes();

CREATE FUNCTION review.lock_publication(target_request uuid, reviewer uuid) RETURNS text
LANGUAGE plpgsql AS $$
DECLARE
    request review.change_requests%ROWTYPE;
BEGIN
    SELECT * INTO STRICT request FROM review.change_requests WHERE request_id = target_request FOR UPDATE;
    IF request.proposer_id = reviewer OR NOT EXISTS (
        SELECT 1 FROM auth.users u JOIN auth.user_roles ur ON ur."UserId" = u."Id"
        JOIN auth.roles role ON role."Id" = ur."RoleId"
        WHERE u."Id" = reviewer AND u."IsActive" AND role."NormalizedName" = 'GIS REVIEWER'
    ) THEN RAISE EXCEPTION 'Reviewer is not eligible' USING ERRCODE = '42501'; END IF;
    IF request.status = 'approved' AND request.reviewer_id = reviewer THEN RETURN 'already_approved'; END IF;
    IF request.status <> 'submitted' THEN RAISE EXCEPTION 'Request is not submitted' USING ERRCODE = '23514'; END IF;
    IF NOT EXISTS (SELECT 1 FROM review.change_items i WHERE i.request_id = target_request) THEN
        RAISE EXCEPTION 'Request has no items' USING ERRCODE = '23514';
    END IF;
    PERFORM f.feature_id FROM gis.feature_registry f JOIN review.change_items i USING (feature_id)
    WHERE i.request_id = target_request ORDER BY f.feature_id FOR UPDATE OF f;
    IF EXISTS (
        SELECT 1 FROM review.change_items i
        WHERE i.request_id = target_request AND (
            NOT EXISTS (SELECT 1 FROM auth.access_grants g WHERE g.user_id = reviewer
                AND g.scope_id = request.scope_id AND g.layer_id = i.layer_id AND g.action = 'Review')
            OR (i.feature_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM auth.feature_scopes fs
                WHERE fs.feature_id = i.feature_id AND fs.scope_id = request.scope_id))
        )
    ) THEN RAISE EXCEPTION 'Missing review grant or feature scope' USING ERRCODE = '42501'; END IF;
    IF EXISTS (
        SELECT 1 FROM review.change_items i LEFT JOIN gis.feature_registry f USING (feature_id)
        LEFT JOIN review.base_versions b ON b.item_id = i.item_id
        WHERE i.request_id = target_request AND i.feature_id IS NOT NULL
        AND (f.version IS DISTINCT FROM i.base_version OR f.archived OR b.item_id IS NULL)
    ) THEN RAISE EXCEPTION 'Feature base version is stale or missing' USING ERRCODE = '40001'; END IF;
    PERFORM set_config('hayyiz.actor_id', reviewer::text, true);
    RETURN 'ready';
END $$;
