CREATE SCHEMA docs;
CREATE SCHEMA chat;

CREATE TABLE chat.conversations (
    conversation_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    created_by uuid NOT NULL REFERENCES auth.users ("Id"),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE TABLE chat.members (
    conversation_id uuid NOT NULL REFERENCES chat.conversations,
    user_id uuid NOT NULL REFERENCES auth.users ("Id"),
    joined_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (conversation_id, user_id)
);
CREATE INDEX ON chat.members (user_id, conversation_id);
CREATE TABLE chat.messages (
    message_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    conversation_id uuid NOT NULL REFERENCES chat.conversations,
    sender_id uuid NOT NULL,
    client_message_id uuid NOT NULL,
    sent_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    body text NOT NULL,
    reply_to_message_id uuid,
    FOREIGN KEY (conversation_id, sender_id) REFERENCES chat.members,
    UNIQUE (sender_id, client_message_id),
    UNIQUE (conversation_id, message_id),
    FOREIGN KEY (conversation_id, reply_to_message_id) REFERENCES chat.messages (conversation_id, message_id),
    CHECK (reply_to_message_id IS DISTINCT FROM message_id)
);
CREATE INDEX ON chat.messages (conversation_id, sent_at DESC, message_id DESC);

CREATE TABLE docs.documents (
    document_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    context text NOT NULL CHECK (context IN ('feature', 'message')),
    title text NOT NULL CHECK (length(btrim(title)) > 0),
    created_by uuid NOT NULL REFERENCES auth.users ("Id"),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    last_version integer NOT NULL DEFAULT 0 CHECK (last_version >= 0),
    UNIQUE (document_id, context)
);
CREATE TABLE docs.feature_documents (
    feature_id uuid NOT NULL REFERENCES gis.feature_registry,
    document_id uuid NOT NULL,
    context text GENERATED ALWAYS AS ('feature'::text) STORED,
    linked_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (feature_id, document_id),
    UNIQUE (document_id),
    FOREIGN KEY (document_id, context) REFERENCES docs.documents (document_id, context)
);
CREATE INDEX ON docs.feature_documents (feature_id, linked_at DESC, document_id DESC);
CREATE TABLE chat.message_documents (
    message_id uuid NOT NULL REFERENCES chat.messages,
    document_id uuid NOT NULL,
    context text GENERATED ALWAYS AS ('message'::text) STORED,
    PRIMARY KEY (message_id, document_id),
    UNIQUE (document_id),
    FOREIGN KEY (document_id, context) REFERENCES docs.documents (document_id, context)
);

CREATE TABLE docs.document_versions (
    document_id uuid NOT NULL REFERENCES docs.documents,
    version_no integer NOT NULL CHECK (version_no > 0),
    upload_key uuid NOT NULL,
    uploaded_by uuid NOT NULL REFERENCES auth.users ("Id"),
    uploaded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    original_filename text NOT NULL CHECK (length(btrim(original_filename)) > 0),
    content_type text NOT NULL CHECK (length(btrim(content_type)) > 0),
    document_date date,
    content bytea NOT NULL CHECK (octet_length(content) > 0),
    size_bytes integer GENERATED ALWAYS AS (octet_length(content)) STORED,
    sha256 bytea GENERATED ALWAYS AS (sha256(content)) STORED,
    PRIMARY KEY (document_id, version_no),
    UNIQUE (document_id, upload_key)
);

CREATE FUNCTION docs.append_version(
    target_document uuid, actor uuid, request_key uuid, filename text,
    media_type text, file_bytes bytea, business_date date
) RETURNS integer LANGUAGE plpgsql AS $$
DECLARE
    current_version integer;
    existing_version integer;
    same_upload boolean;
    document_context text;
BEGIN
    SELECT d.last_version, d.context INTO STRICT current_version, document_context
    FROM docs.documents d WHERE d.document_id = target_document FOR UPDATE;

    IF document_context = 'feature' AND NOT EXISTS (
        SELECT 1 FROM docs.feature_documents f WHERE f.document_id = target_document
    ) THEN
        RAISE EXCEPTION 'Feature link is required' USING ERRCODE = '23503';
    END IF;
    IF document_context = 'message' AND NOT EXISTS (
        SELECT 1 FROM chat.message_documents attachment
        JOIN chat.messages message USING (message_id)
        JOIN chat.members member ON member.conversation_id = message.conversation_id
        JOIN auth.users u ON u."Id" = member.user_id AND u."IsActive"
        WHERE attachment.document_id = target_document AND member.user_id = actor AND message.sender_id = actor
    ) THEN
        RAISE EXCEPTION 'Only the sending conversation member can upload' USING ERRCODE = '42501';
    END IF;

    SELECT v.version_no, v.uploaded_by IS NOT DISTINCT FROM actor
        AND (v.original_filename, v.content_type, v.document_date, v.size_bytes, v.sha256)
            IS NOT DISTINCT FROM (filename, media_type, business_date, octet_length(file_bytes), sha256(file_bytes))
    INTO existing_version, same_upload
    FROM docs.document_versions v WHERE v.document_id = target_document AND v.upload_key = request_key;
    IF FOUND THEN
        IF NOT same_upload THEN
            RAISE EXCEPTION 'Upload key is already in use' USING ERRCODE = '23505';
        END IF;
        RETURN existing_version;
    END IF;

    current_version := current_version + 1;
    INSERT INTO docs.document_versions
        (document_id, version_no, upload_key, uploaded_by, original_filename, content_type, document_date, content)
    VALUES (target_document, current_version, request_key, actor, filename, media_type, business_date, file_bytes);
    UPDATE docs.documents SET last_version = current_version WHERE document_id = target_document;
    RETURN current_version;
END $$;

CREATE VIEW docs.document_version_metadata AS
SELECT document_id, version_no, uploaded_by, uploaded_at, original_filename, content_type,
       document_date, size_bytes, encode(sha256, 'hex') AS sha256_hex
FROM docs.document_versions;

CREATE VIEW docs.feature_document_versions AS
SELECT f.feature_id, d.title, f.linked_at, v.*
FROM docs.feature_documents f JOIN docs.documents d USING (document_id)
JOIN docs.document_version_metadata v USING (document_id);

CREATE VIEW chat.message_document_versions AS
SELECT attachment.message_id, message.conversation_id, d.title, v.*
FROM chat.message_documents attachment JOIN chat.messages message USING (message_id)
JOIN docs.documents d USING (document_id) JOIN docs.document_version_metadata v USING (document_id);

CREATE FUNCTION docs.feature_has_grant(feature uuid, actor uuid, action_name text) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT 1 FROM gis.feature_registry f
        JOIN auth.feature_scopes s USING (feature_id)
        JOIN auth.access_grants g ON g.scope_id=s.scope_id AND g.layer_id=f.layer_id
        JOIN auth.users u ON u."Id"=g.user_id AND u."IsActive"
        WHERE f.feature_id=feature AND g.user_id=actor AND g.action=action_name
    );
$$;

CREATE TABLE imports.jobs (
    job_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    requested_by uuid NOT NULL REFERENCES auth.users ("Id"),
    client_job_id uuid NOT NULL,
    original_filename text NOT NULL CHECK (length(btrim(original_filename)) > 0),
    source_content bytea NOT NULL CHECK (octet_length(source_content) > 0),
    source_sha256 bytea GENERATED ALWAYS AS (sha256(source_content)) STORED,
    source_crs text,
    target_layer_id text REFERENCES catalog.layers,
    requested_layer_name text,
    field_mapping jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(field_mapping) = 'object'),
    status text NOT NULL DEFAULT 'queued' CHECK (status IN
        ('queued', 'parsing', 'preview_ready', 'submitted', 'published', 'rejected', 'failed')),
    next_source_row bigint NOT NULL DEFAULT 1 CHECK (next_source_row > 0),
    error_details jsonb,
    publish_request_id uuid UNIQUE REFERENCES review.change_requests,
    published_layer_id text REFERENCES catalog.layers,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    UNIQUE (requested_by, client_job_id),
    CHECK (num_nonnulls(target_layer_id, requested_layer_name) = 1),
    CHECK ((status = 'published') = (published_layer_id IS NOT NULL)),
    CHECK (status NOT IN ('submitted', 'published', 'rejected') OR publish_request_id IS NOT NULL)
);
CREATE INDEX ON imports.jobs (status, created_at, job_id);
CREATE INDEX ON imports.jobs (requested_by, created_at DESC);
CREATE TABLE imports.proposed_layer_fields (
    job_id uuid NOT NULL REFERENCES imports.jobs ON DELETE CASCADE,
    ordinal integer NOT NULL CHECK (ordinal > 0),
    field_name text NOT NULL CHECK (length(btrim(field_name)) > 0),
    data_type text NOT NULL,
    nullable boolean NOT NULL,
    PRIMARY KEY (job_id, field_name),
    UNIQUE (job_id, ordinal)
);
CREATE TABLE imports.staged_features (
    job_id uuid NOT NULL REFERENCES imports.jobs ON DELETE CASCADE,
    source_row bigint NOT NULL CHECK (source_row > 0),
    source_key text,
    source_values jsonb NOT NULL CHECK (jsonb_typeof(source_values) = 'object'),
    mapped_values jsonb CHECK (jsonb_typeof(mapped_values) = 'object'),
    shape geometry,
    status text NOT NULL CHECK (status IN ('ready', 'conflict', 'duplicate', 'rejected')),
    errors jsonb NOT NULL DEFAULT '[]' CHECK (jsonb_typeof(errors) = 'array'),
    PRIMARY KEY (job_id, source_row),
    CHECK (status = 'ready' OR errors <> '[]'::jsonb)
);
CREATE INDEX ON imports.staged_features (job_id, status, source_row);
