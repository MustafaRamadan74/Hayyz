CREATE TABLE operations.document_removals (
    removal_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    document_id uuid NOT NULL REFERENCES docs.documents,
    selected_version int,
    expected_version int NOT NULL CHECK (expected_version>0),
    requested_by uuid NOT NULL REFERENCES auth.users ("Id"),
    requester_name text NOT NULL,
    requested_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    request_reason text NOT NULL CHECK (length(btrim(request_reason)) BETWEEN 1 AND 4000),
    decided_by uuid REFERENCES auth.users ("Id"),
    decider_name text,
    decided_at timestamptz,
    decision text CHECK (decision IN ('Approved','Rejected')),
    decision_reason text,
    restored_by uuid REFERENCES auth.users ("Id"),
    restored_at timestamptz,
    restore_reason text,
    external_status text NOT NULL DEFAULT 'None' CHECK (external_status IN ('None','RestrictionPending','Restored')),
    FOREIGN KEY (document_id,selected_version) REFERENCES docs.document_versions,
    CHECK (requested_by IS DISTINCT FROM decided_by),
    CHECK ((decision IS NULL) = (decided_by IS NULL) AND (decision IS NULL) = (decider_name IS NULL)
        AND (decision IS NULL) = (decided_at IS NULL) AND (decision IS NULL) = (decision_reason IS NULL)),
    CHECK ((restored_by IS NULL)=(restored_at IS NULL))
);
CREATE UNIQUE INDEX pending_document_removal ON operations.document_removals (document_id,selected_version)
    NULLS NOT DISTINCT WHERE decision IS NULL;

CREATE TABLE operations.document_archive_entries (
    removal_id uuid NOT NULL REFERENCES operations.document_removals,
    document_id uuid NOT NULL,
    version_no int NOT NULL,
    snapshot jsonb NOT NULL CHECK (jsonb_typeof(snapshot)='object'),
    archived_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    restored_at timestamptz,
    PRIMARY KEY (removal_id,document_id,version_no),
    FOREIGN KEY (document_id,version_no) REFERENCES docs.document_versions
);
CREATE UNIQUE INDEX active_document_archive ON operations.document_archive_entries (document_id,version_no)
    WHERE restored_at IS NULL;

CREATE FUNCTION operations.version_available(document uuid, source_version int) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
    SELECT NOT EXISTS (SELECT FROM operations.document_archive_entries x WHERE x.document_id=document
        AND x.version_no=source_version AND x.restored_at IS NULL);
$$;

CREATE FUNCTION operations.allow_document_append(document uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
    SELECT NOT EXISTS (SELECT FROM operations.document_removals x WHERE x.document_id=document
        AND x.selected_version IS NULL AND x.decision='Approved' AND x.restored_at IS NULL);
$$;

CREATE OR REPLACE FUNCTION docs.can_open_feature_version(feature uuid, document uuid, source_version int, actor uuid)
RETURNS boolean LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
    SELECT operations.version_available(document,source_version) AND docs.feature_has_grant(feature, actor, 'View') AND COALESCE(
        (SELECT operations.can_open(s.ticket_id, actor) OR (
            operations.covers(s.ticket_id, actor, 'View') AND EXISTS (
                SELECT FROM operations.accepted_sources approved
                WHERE approved.document_id=document AND approved.version_no=source_version
            )
        ) FROM operations.ticket_sources s WHERE s.document_id=document AND s.version_no=source_version),
        docs.can_read_legacy_feature_file(feature, actor)
    );
$$;

CREATE FUNCTION operations.document_scopes(document uuid) RETURNS TABLE(layer_id text,scope_id uuid)
LANGUAGE sql STABLE SET search_path=pg_catalog,pg_temp AS $$
    SELECT t.layer_id,ts.scope_id FROM operations.ticket_sources x
    JOIN operations.tickets t USING (ticket_id) JOIN operations.ticket_scopes ts USING (ticket_id)
    WHERE x.document_id=document
    UNION
    SELECT f.layer_id,s.scope_id FROM docs.feature_documents link JOIN gis.feature_registry f USING (feature_id)
    JOIN auth.feature_scopes s USING (feature_id) WHERE link.document_id=document;
$$;

CREATE FUNCTION operations.can_manage_document_removal(document uuid, actor uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,pg_temp AS $$
    SELECT EXISTS (SELECT FROM operations.document_scopes(document))
        AND NOT EXISTS (
            SELECT FROM operations.document_scopes(document) s WHERE NOT EXISTS (
                SELECT FROM auth.effective_grants g WHERE g.user_id=actor AND g.layer_id=s.layer_id
                    AND g.scope_id=s.scope_id AND g.action='DecideRemoval'
            )
        );
$$;

CREATE FUNCTION operations.request_document_removal(document uuid, requested_version int, expected_latest int,
    actor uuid, explanation text) RETURNS uuid
LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE source docs.documents%ROWTYPE;
DECLARE chosen int;
DECLARE requester text;
DECLARE result uuid;
BEGIN
    SELECT * INTO source FROM docs.documents WHERE document_id=document AND context IN ('feature','planning') FOR UPDATE;
    IF NOT FOUND THEN RETURN NULL; END IF;
    SELECT u."UserName" INTO requester FROM auth.users u WHERE u."Id"=actor AND u."IsActive";
    IF NOT FOUND THEN RETURN NULL; END IF;
    chosen := coalesce(requested_version,source.last_version);
    IF NOT EXISTS (
        SELECT FROM docs.document_versions v WHERE v.document_id=document AND v.version_no=chosen
            AND (v.uploaded_by=actor OR (requested_version IS NULL AND source.created_by=actor))
    ) OR NOT (
        EXISTS (
            SELECT FROM docs.feature_documents l WHERE l.document_id=document
                AND docs.can_open_feature_version(l.feature_id,document,chosen,actor)
                AND docs.feature_has_grant(l.feature_id,actor,'UploadDocument')
        ) OR EXISTS (
            SELECT FROM operations.ticket_sources x
            WHERE x.document_id=document AND x.version_no=chosen
                AND operations.can_open(x.ticket_id,actor)
                AND operations.covers(x.ticket_id,actor,'UploadPlanningSource')
        )
    ) THEN RETURN NULL; END IF;
    IF source.last_version<>expected_latest OR NOT operations.version_available(document,chosen) THEN
        RAISE EXCEPTION 'The source version changed or was already archived' USING ERRCODE='40001';
    END IF;

    INSERT INTO operations.document_removals (document_id,selected_version,expected_version,requested_by,requester_name,request_reason)
    VALUES (document,requested_version,expected_latest,actor,requester,explanation)
    ON CONFLICT (document_id,selected_version) WHERE decision IS NULL DO NOTHING RETURNING removal_id INTO result;
    IF NOT FOUND THEN RAISE EXCEPTION 'An equivalent removal is pending' USING ERRCODE='40001'; END IF;
    RETURN result;
END $$;

CREATE FUNCTION operations.decide_document_removal(target uuid, actor uuid, accepted boolean, explanation text)
RETURNS boolean LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE removal operations.document_removals%ROWTYPE;
DECLARE source docs.documents%ROWTYPE;
DECLARE reviewer text;
DECLARE restriction text := 'None';
BEGIN
    SELECT * INTO removal FROM operations.document_removals WHERE removal_id=target FOR UPDATE;
    IF NOT FOUND OR removal.requested_by=actor OR removal.decision IS NOT NULL
        OR NOT operations.can_manage_document_removal(removal.document_id,actor) THEN RETURN false; END IF;
    SELECT * INTO source FROM docs.documents WHERE document_id=removal.document_id FOR UPDATE;
    IF NOT FOUND OR source.last_version<>removal.expected_version THEN RETURN false; END IF;
    SELECT u."UserName" INTO reviewer FROM auth.users u WHERE u."Id"=actor AND u."IsActive";
    IF NOT FOUND THEN RETURN false; END IF;
    IF accepted THEN
        INSERT INTO operations.document_archive_entries (removal_id,document_id,version_no,snapshot)
        SELECT target,v.document_id,v.version_no,jsonb_build_object('title',source.title,
            'originalFilename',v.original_filename,'sha256',encode(v.sha256,'hex'),'uploadedBy',v.uploaded_by,
            'uploadedAt',v.uploaded_at,'context',source.context,'size',v.size_bytes)
        FROM docs.document_versions v WHERE v.document_id=removal.document_id
            AND (removal.selected_version IS NULL OR removal.selected_version=v.version_no)
            AND operations.version_available(v.document_id,v.version_no);
        IF NOT FOUND THEN RETURN false; END IF;
        IF EXISTS (
            SELECT FROM docs.share_copies c JOIN operations.document_archive_entries x USING (document_id,version_no)
            WHERE x.removal_id=target
        ) THEN restriction := 'RestrictionPending'; END IF;
    END IF;
    UPDATE operations.document_removals SET decision=CASE WHEN accepted THEN 'Approved' ELSE 'Rejected' END,
        decided_by=actor,decider_name=reviewer,decided_at=clock_timestamp(),decision_reason=explanation,
        external_status=restriction WHERE removal_id=target;
    RETURN true;
END $$;

CREATE FUNCTION operations.restore_document_removal(target uuid, actor uuid, explanation text)
RETURNS boolean LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE removal operations.document_removals%ROWTYPE;
BEGIN
    SELECT * INTO removal FROM operations.document_removals WHERE removal_id=target FOR UPDATE;
    IF NOT FOUND OR removal.decision IS DISTINCT FROM 'Approved' OR removal.restored_at IS NOT NULL
        OR NOT operations.can_manage_document_removal(removal.document_id,actor) THEN RETURN false; END IF;
    PERFORM 1 FROM docs.documents WHERE document_id=removal.document_id FOR UPDATE;
    IF NOT FOUND THEN RETURN false; END IF;
    UPDATE operations.document_archive_entries SET restored_at=clock_timestamp()
    WHERE removal_id=target AND restored_at IS NULL;
    UPDATE operations.document_removals SET restored_by=actor,restored_at=clock_timestamp(),
        restore_reason=explanation,external_status=CASE WHEN external_status='RestrictionPending' THEN 'Restored' ELSE 'None' END
    WHERE removal_id=target;
    RETURN true;
END $$;

REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA operations FROM PUBLIC;
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT EXECUTE ON FUNCTION operations.version_available(uuid,int),operations.allow_document_append(uuid),
            operations.document_scopes(uuid),operations.can_manage_document_removal(uuid,uuid),
            operations.request_document_removal(uuid,int,int,uuid,text),
            operations.decide_document_removal(uuid,uuid,boolean,text),
            operations.restore_document_removal(uuid,uuid,text) TO hayyiz_api;
        GRANT SELECT,INSERT ON operations.document_removals,operations.document_archive_entries TO hayyiz_api;
        GRANT UPDATE (decided_by,decider_name,decided_at,decision,decision_reason,restored_by,restored_at,
            restore_reason,external_status) ON operations.document_removals TO hayyiz_api;
        GRANT UPDATE (restored_at) ON operations.document_archive_entries TO hayyiz_api;
    END IF;
END $$;


CREATE OR REPLACE FUNCTION operations.submit_document(target uuid, actor uuid, expected int, target_document uuid,
    source_version int, explanation text) RETURNS boolean
LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
DECLARE work operations.tickets%ROWTYPE;
BEGIN
    SELECT * INTO work FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    IF NOT FOUND OR NOT operations.can_open(target,actor) OR NOT operations.covers(target,actor,'ClaimTask')
        OR NOT operations.covers(target,actor,'ProposeEdit') THEN RETURN false; END IF;
    IF work.revision<>expected OR work.source_type<>'feature_document'
       OR work.status NOT IN ('Assigned','InProgress','Returned')
       OR NOT EXISTS (SELECT FROM operations.tasks WHERE ticket_id=target AND assigned_to=actor
            AND stage='Edit' AND completed_at IS NULL)
       OR NOT EXISTS (
            SELECT FROM operations.ticket_sources s JOIN docs.documents d USING (document_id)
            WHERE s.ticket_id=target AND s.document_id=target_document AND s.version_no=source_version
                AND d.last_version=s.version_no AND operations.version_available(s.document_id,s.version_no)
       ) OR EXISTS (
           SELECT FROM operations.ticket_proposals p JOIN review.change_requests r USING (request_id)
           WHERE p.ticket_id=target AND r.status IN ('draft','submitted')
       ) THEN RETURN false; END IF;
    INSERT INTO operations.document_reviews (ticket_id,document_id,version_no,submitted_by,submit_reason)
    VALUES (target,target_document,source_version,actor,explanation);
    UPDATE operations.tasks SET completed_at=clock_timestamp() WHERE ticket_id=target AND completed_at IS NULL;
    INSERT INTO operations.tasks (ticket_id,stage) VALUES (target,'Review');
    UPDATE operations.tickets SET status='AwaitingReview',revision=revision+1,updated_at=clock_timestamp()
    WHERE ticket_id=target;
    PERFORM operations.append_event(target,actor,'Submitted',jsonb_build_object(
        'documentId',target_document,'versionNo',source_version,'reason',explanation));
    RETURN true;
END $$;


CREATE OR REPLACE FUNCTION operations.decide_document(target uuid, actor uuid, expected int, accepted boolean, explanation text)
RETURNS boolean LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
DECLARE work operations.tickets%ROWTYPE;
DECLARE pending operations.document_reviews%ROWTYPE;
BEGIN
    SELECT * INTO work FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    IF NOT FOUND OR NOT operations.covers(target,actor,'View') OR NOT operations.covers(target,actor,'Review')
        THEN RETURN false; END IF;
    SELECT * INTO pending FROM operations.document_reviews WHERE ticket_id=target AND decision IS NULL;
    IF NOT FOUND OR pending.submitted_by=actor OR work.created_by=actor OR work.status<>'AwaitingReview'
       OR work.revision<>expected OR EXISTS (
           SELECT FROM docs.document_versions v WHERE v.document_id=pending.document_id
                AND v.version_no=pending.version_no AND v.uploaded_by=actor
       ) OR (accepted AND NOT EXISTS (
           SELECT FROM docs.documents d WHERE d.document_id=pending.document_id AND d.last_version=pending.version_no AND operations.version_available(pending.document_id,pending.version_no)
       )) THEN RETURN false; END IF;
    UPDATE operations.document_reviews SET decided_by=actor,decision=CASE WHEN accepted THEN 'Approved' ELSE 'Returned' END,
        decision_reason=explanation,decided_at=clock_timestamp() WHERE review_id=pending.review_id;
    UPDATE operations.tasks SET completed_at=clock_timestamp() WHERE ticket_id=target AND completed_at IS NULL;
    IF accepted THEN
        INSERT INTO operations.accepted_sources (ticket_id,document_id,version_no)
        VALUES (target,pending.document_id,pending.version_no);
    ELSE
        INSERT INTO operations.tasks (ticket_id,stage,assigned_to,assigned_at)
        SELECT target,'Edit',eligible.user_id,CASE WHEN eligible.user_id IS NOT NULL THEN clock_timestamp() END
        FROM (SELECT CASE WHEN operations.can_open(target,pending.submitted_by)
            AND operations.covers(target,pending.submitted_by,'ClaimTask') THEN pending.submitted_by END AS user_id) eligible;
    END IF;
    UPDATE operations.tickets SET status=CASE WHEN accepted THEN 'Approved' ELSE 'Returned' END,
        revision=revision+1,updated_at=clock_timestamp() WHERE ticket_id=target;
    PERFORM operations.append_event(target,actor,CASE WHEN accepted THEN 'Approved' ELSE 'Returned' END,
        jsonb_build_object('documentId',pending.document_id,'versionNo',pending.version_no,'reason',explanation));
    RETURN true;
END $$;


CREATE OR REPLACE FUNCTION operations.sync_proposal_decision() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE target uuid;
DECLARE actor uuid;
DECLARE event_action text;
DECLARE work_status text;
BEGIN
    IF NEW.status=OLD.status THEN RETURN NEW; END IF;
    SELECT p.ticket_id INTO target FROM operations.ticket_proposals p WHERE p.request_id=NEW.request_id;
    IF NOT FOUND THEN RETURN NEW; END IF;
    PERFORM 1 FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    actor := CASE WHEN NEW.status='submitted' THEN NEW.proposer_id ELSE NEW.reviewer_id END;
    IF NEW.status IN ('submitted','approved') AND EXISTS (
        SELECT FROM operations.proposal_sources s JOIN docs.documents d USING (document_id)
        WHERE s.request_id=NEW.request_id AND (s.version_no<>d.last_version OR NOT operations.version_available(s.document_id,s.version_no))
    ) THEN RAISE EXCEPTION 'Update the proposal to the current source' USING ERRCODE='40001'; END IF;
    IF NOT operations.can_open(target,actor) OR
       (NEW.status<>'submitted' AND NOT operations.covers(target,actor,'Review')) OR
       (NEW.status<>'submitted' AND EXISTS (
           SELECT FROM operations.tickets t WHERE t.ticket_id=target AND t.created_by=actor
           UNION ALL
           SELECT FROM operations.proposal_sources s JOIN docs.document_versions v USING (document_id,version_no)
           WHERE s.request_id=NEW.request_id AND v.uploaded_by=actor
       )) THEN RAISE EXCEPTION 'A scoped decision on another user''s work is required' USING ERRCODE='42501'; END IF;
    IF NEW.status='submitted' AND NOT EXISTS (
        SELECT FROM operations.tasks WHERE ticket_id=target AND stage='Edit' AND assigned_to=actor AND completed_at IS NULL
    ) THEN RAISE EXCEPTION 'Claim the task before submitting' USING ERRCODE='42501'; END IF;
    UPDATE operations.tasks SET completed_at=clock_timestamp() WHERE ticket_id=target AND completed_at IS NULL;
    CASE NEW.status
        WHEN 'submitted' THEN
            INSERT INTO operations.tasks (ticket_id,stage) VALUES (target,'Review');
            event_action := 'Submitted';
            work_status := 'AwaitingReview';
        WHEN 'approved' THEN
            INSERT INTO operations.accepted_sources (ticket_id,document_id,version_no)
            SELECT ticket_id,document_id,version_no FROM operations.proposal_sources WHERE request_id=NEW.request_id
            ON CONFLICT DO NOTHING;
            event_action := 'Approved';
            work_status := 'Approved';
        WHEN 'rejected' THEN
            INSERT INTO operations.tasks (ticket_id,stage,assigned_to,assigned_at)
            SELECT target,'Edit',eligible.user_id,CASE WHEN eligible.user_id IS NOT NULL THEN clock_timestamp() END
            FROM (SELECT CASE WHEN operations.can_open(target,NEW.proposer_id)
                AND operations.covers(target,NEW.proposer_id,'ClaimTask') THEN NEW.proposer_id END AS user_id) eligible;
            event_action := 'Returned';
            work_status := 'Returned';
    END CASE;
    UPDATE operations.tickets SET status=work_status,revision=revision+1,updated_at=clock_timestamp() WHERE ticket_id=target;
    PERFORM operations.append_event(target,actor,event_action,jsonb_build_object(
        'requestId',NEW.request_id,'reason',NEW.decision_reason));
    RETURN NEW;
END $$;
