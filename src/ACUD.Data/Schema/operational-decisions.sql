CREATE TABLE operations.document_reviews (
    review_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    ticket_id uuid NOT NULL,
    document_id uuid NOT NULL,
    version_no int NOT NULL,
    submitted_by uuid NOT NULL REFERENCES auth.users ("Id"),
    submit_reason text NOT NULL CHECK (length(btrim(submit_reason)) BETWEEN 1 AND 4000),
    submitted_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    decided_by uuid REFERENCES auth.users ("Id"),
    decision text CHECK (decision IN ('Approved','Returned')),
    decision_reason text,
    decided_at timestamptz,
    FOREIGN KEY (ticket_id,document_id,version_no) REFERENCES operations.ticket_sources,
    CHECK ((decided_by IS NULL AND decision IS NULL AND decided_at IS NULL)
        OR (decided_by IS NOT NULL AND decision IS NOT NULL AND decided_at IS NOT NULL)),
    CHECK (decided_by IS DISTINCT FROM submitted_by),
    CHECK (decision IS DISTINCT FROM 'Returned' OR nullif(btrim(decision_reason),'') IS NOT NULL)
);
CREATE UNIQUE INDEX document_review_open ON operations.document_reviews (ticket_id) WHERE decision IS NULL;

CREATE TABLE operations.accepted_sources (
    ticket_id uuid NOT NULL,
    document_id uuid NOT NULL,
    version_no int NOT NULL,
    accepted_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (document_id,version_no),
    FOREIGN KEY (ticket_id,document_id,version_no) REFERENCES operations.ticket_sources
);

CREATE OR REPLACE FUNCTION docs.can_open_feature_version(feature uuid, document uuid, source_version int, actor uuid)
RETURNS boolean LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
    SELECT docs.feature_has_grant(feature, actor, 'View') AND COALESCE(
        (SELECT operations.can_open(s.ticket_id, actor) OR (
            operations.covers(s.ticket_id, actor, 'View') AND EXISTS (
                SELECT FROM operations.accepted_sources approved
                WHERE approved.document_id=document AND approved.version_no=source_version
            )
        ) FROM operations.ticket_sources s WHERE s.document_id=document AND s.version_no=source_version),
        docs.can_read_legacy_feature_file(feature, actor)
    );
$$;

CREATE FUNCTION operations.append_event(target uuid, actor uuid, event_action text, extra jsonb)
RETURNS void LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
DECLARE new_event bigint;
BEGIN
    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    INSERT INTO operations.events (ticket_id,action,operation_id,details)
    VALUES (target,event_action,gen_random_uuid(),extra) RETURNING event_id INTO new_event;
    INSERT INTO operations.notifications (event_id,recipient_id)
    SELECT new_event, participant.user_id FROM (
        SELECT t.created_by AS user_id FROM operations.tickets t WHERE t.ticket_id=target
        UNION
        SELECT task.assigned_to FROM operations.tasks task WHERE task.ticket_id=target AND task.assigned_to IS NOT NULL
        UNION
        SELECT granted.user_id FROM operations.tickets t JOIN operations.ticket_scopes ts USING (ticket_id)
        JOIN auth.effective_grants granted ON granted.layer_id=t.layer_id AND granted.scope_id=ts.scope_id
        WHERE t.ticket_id=target AND granted.action='Review' AND event_action='Submitted'
    ) participant
    WHERE participant.user_id<>actor AND operations.can_open(target,participant.user_id);
END $$;

CREATE FUNCTION operations.submit_document(target uuid, actor uuid, expected int, target_document uuid,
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
                AND d.last_version=s.version_no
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

CREATE FUNCTION operations.decide_document(target uuid, actor uuid, expected int, accepted boolean, explanation text)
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
           SELECT FROM docs.documents d WHERE d.document_id=pending.document_id AND d.last_version=pending.version_no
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

CREATE FUNCTION operations.attach_proposal(target uuid, proposal uuid, actor uuid, source_document uuid,
    source_version int) RETURNS boolean
LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
DECLARE work operations.tickets%ROWTYPE;
DECLARE exact_current_source boolean;
BEGIN
    SELECT * INTO work FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    IF NOT FOUND OR work.status NOT IN ('Assigned','InProgress','Returned')
       OR NOT operations.can_open(target,actor) OR NOT operations.covers(target,actor,'ClaimTask')
       OR NOT operations.covers(target,actor,'ProposeEdit') OR NOT EXISTS (
           SELECT FROM operations.tasks task WHERE task.ticket_id=target AND task.stage='Edit'
                AND task.assigned_to=actor AND task.completed_at IS NULL
       ) OR NOT EXISTS (
           SELECT FROM review.change_requests r JOIN operations.ticket_scopes s USING (scope_id)
           WHERE r.request_id=proposal AND r.proposer_id=actor AND r.status='draft' AND s.ticket_id=target
       ) OR (SELECT count(*) FROM operations.ticket_scopes WHERE ticket_id=target)<>1 OR EXISTS (
           SELECT FROM review.change_items i WHERE i.request_id=proposal AND i.layer_id<>work.layer_id
       ) OR EXISTS (
           SELECT FROM operations.ticket_proposals p JOIN review.change_requests r USING (request_id)
           WHERE p.ticket_id=target AND r.status IN ('draft','submitted')
       ) THEN RETURN false; END IF;
    IF work.source_type='planning' THEN
        SELECT EXISTS (
            SELECT FROM operations.ticket_sources s JOIN docs.documents d USING (document_id)
            WHERE s.ticket_id=target AND s.document_id=source_document
                AND s.version_no=source_version AND s.version_no=d.last_version
        ) INTO exact_current_source;
        IF exact_current_source IS DISTINCT FROM true THEN
            RAISE EXCEPTION 'Reload the current CAD source before saving the linked draft' USING ERRCODE='40001';
        END IF;
    END IF;
    INSERT INTO operations.ticket_proposals VALUES (target,proposal);
    INSERT INTO operations.proposal_sources
        SELECT target,proposal,s.document_id,s.version_no
        FROM operations.ticket_sources s JOIN docs.documents d USING (document_id)
        WHERE s.ticket_id=target AND s.version_no=d.last_version;
    IF NOT FOUND THEN RAISE EXCEPTION 'No current source belongs to the ticket' USING ERRCODE='40001'; END IF;
    UPDATE operations.tickets SET status='InProgress',revision=revision+1,updated_at=clock_timestamp() WHERE ticket_id=target;
    PERFORM operations.append_event(target,actor,'ProposalSaved',jsonb_build_object('requestId',proposal));
    RETURN true;
END $$;

CREATE FUNCTION operations.sync_proposal_decision() RETURNS trigger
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
        WHERE s.request_id=NEW.request_id AND s.version_no<>d.last_version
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
CREATE TRIGGER sync_operational_proposal AFTER UPDATE OF status ON review.change_requests
FOR EACH ROW EXECUTE FUNCTION operations.sync_proposal_decision();

REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA operations FROM PUBLIC;
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA operations TO hayyiz_api;
        GRANT SELECT, INSERT, UPDATE ON operations.document_reviews TO hayyiz_api;
        GRANT SELECT, INSERT ON operations.accepted_sources TO hayyiz_api;
        GRANT UPDATE (completed_at) ON operations.tasks TO hayyiz_api;
        GRANT INSERT ON operations.ticket_proposals,operations.proposal_sources TO hayyiz_api;
    END IF;
END $$;
