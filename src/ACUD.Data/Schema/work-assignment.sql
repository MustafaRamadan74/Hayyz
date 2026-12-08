CREATE FUNCTION operations.can_edit_ticket(target uuid, actor uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,pg_temp AS $$
    SELECT operations.covers(target,actor,'View')
       AND operations.covers(target,actor,'ClaimTask')
       AND operations.covers(target,actor,'ReadSource')
       AND operations.covers(target,actor,'ProposeEdit');
$$;

CREATE FUNCTION operations.add_assignment_event(target uuid, actor uuid, event_action text,
    previous_actor uuid, next_actor uuid, explanation text) RETURNS void
LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE created_event bigint;
BEGIN
    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    INSERT INTO operations.events (ticket_id,action,operation_id,details)
    VALUES (target,event_action,gen_random_uuid(),jsonb_build_object(
        'fromUserId',previous_actor,'assignedTo',next_actor,'reason',explanation))
    RETURNING event_id INTO created_event;

    INSERT INTO operations.notifications (event_id,recipient_id)
    SELECT created_event,candidate.user_id FROM (
        SELECT t.created_by AS user_id FROM operations.tickets t WHERE t.ticket_id=target
        UNION
        SELECT g.user_id FROM operations.tickets t JOIN operations.ticket_scopes s USING (ticket_id)
        JOIN auth.effective_grants g ON g.layer_id=t.layer_id AND g.scope_id=s.scope_id AND g.action='ClaimTask'
        WHERE t.ticket_id=target AND (next_actor IS NULL OR g.user_id=next_actor)
            AND operations.can_edit_ticket(target,g.user_id)
    ) candidate WHERE candidate.user_id<>actor AND operations.can_open(target,candidate.user_id);
END $$;

CREATE OR REPLACE FUNCTION operations.claim_task(target uuid, actor uuid) RETURNS boolean
LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE previous uuid;
BEGIN
    PERFORM 1 FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    IF NOT FOUND OR NOT operations.can_edit_ticket(target,actor) THEN RETURN false; END IF;
    SELECT assigned_to INTO previous FROM operations.tasks
    WHERE ticket_id=target AND stage='Edit' AND completed_at IS NULL FOR UPDATE;
    IF NOT FOUND OR (previous IS NOT NULL AND operations.can_edit_ticket(target,previous)) THEN RETURN false; END IF;
    UPDATE operations.tasks SET assigned_to=actor,assigned_at=clock_timestamp()
    WHERE ticket_id=target AND stage='Edit' AND completed_at IS NULL;
    UPDATE operations.tickets SET status='Assigned',revision=revision+1,updated_at=clock_timestamp() WHERE ticket_id=target;
    PERFORM operations.add_assignment_event(target,actor,'TaskClaimed',previous,actor,'');
    RETURN true;
END $$;

CREATE FUNCTION operations.assign_task(target uuid, actor uuid, expected_revision int, recipient uuid, explanation text)
RETURNS boolean LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE work operations.tickets%ROWTYPE;
DECLARE task operations.tasks%ROWTYPE;
BEGIN
    SELECT * INTO work FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    IF NOT FOUND OR work.revision<>expected_revision OR NOT operations.covers(target,actor,'ManageUsers') THEN RETURN false; END IF;
    SELECT * INTO task FROM operations.tasks WHERE ticket_id=target AND stage='Edit' AND completed_at IS NULL FOR UPDATE;
    IF NOT FOUND OR task.assigned_to IS NOT DISTINCT FROM recipient
       OR (recipient IS NOT NULL AND NOT operations.can_edit_ticket(target,recipient)) THEN RETURN false; END IF;
    UPDATE operations.tasks SET assigned_to=recipient,assigned_at=CASE WHEN recipient IS NOT NULL THEN clock_timestamp() END
    WHERE task_id=task.task_id;
    UPDATE operations.tickets SET status=CASE WHEN recipient IS NULL THEN 'Incoming' ELSE 'Assigned' END,
        revision=revision+1,updated_at=clock_timestamp() WHERE ticket_id=target;
    PERFORM operations.add_assignment_event(target,actor,'TaskReassigned',task.assigned_to,recipient,explanation);
    RETURN true;
END $$;

CREATE FUNCTION operations.return_ineligible_tasks() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE subject uuid;
DECLARE administrator uuid := nullif(current_setting('hayyiz.actor_id',true),'')::uuid;
DECLARE candidate record;
BEGIN
    IF TG_TABLE_NAME='users' THEN
        IF OLD."IsActive" IS NOT DISTINCT FROM NEW."IsActive" OR NEW."IsActive" THEN RETURN NULL; END IF;
        subject := OLD."Id";
    ELSIF TG_TABLE_NAME='access_grants' THEN
        subject := OLD.user_id;
        IF OLD.action NOT IN ('View','ClaimTask','ReadSource','ProposeEdit') THEN RETURN NULL; END IF;
    ELSE
        subject := OLD."UserId";
    END IF;
    IF administrator IS NULL THEN RETURN NULL; END IF;

    FOR candidate IN
        SELECT t.ticket_id, w.task_id FROM operations.tasks w JOIN operations.tickets t USING (ticket_id)
        WHERE w.assigned_to=subject AND w.stage='Edit' AND w.completed_at IS NULL
            AND NOT operations.can_edit_ticket(t.ticket_id,subject)
        ORDER BY t.ticket_id FOR UPDATE OF t,w SKIP LOCKED
    LOOP
        UPDATE operations.tasks SET assigned_to=NULL,assigned_at=NULL WHERE task_id=candidate.task_id;
        UPDATE operations.tickets SET status='Incoming',revision=revision+1,updated_at=clock_timestamp()
        WHERE ticket_id=candidate.ticket_id;
        PERFORM operations.add_assignment_event(candidate.ticket_id,administrator,'TaskReleased',subject,NULL,'Editor access changed');
    END LOOP;
    RETURN NULL;
END $$;

CREATE TRIGGER requeue_after_grant_change AFTER DELETE OR UPDATE ON auth.access_grants
FOR EACH ROW EXECUTE FUNCTION operations.return_ineligible_tasks();
CREATE TRIGGER requeue_after_role_removal AFTER DELETE ON auth.user_roles
FOR EACH ROW EXECUTE FUNCTION operations.return_ineligible_tasks();
CREATE TRIGGER requeue_after_account_disable AFTER UPDATE OF "IsActive" ON auth.users
FOR EACH ROW EXECUTE FUNCTION operations.return_ineligible_tasks();

CREATE FUNCTION operations.can_discuss(target uuid, actor uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,pg_temp AS $$
    SELECT operations.can_open(target,actor) AND (
        operations.covers(target,actor,'Review')
        OR EXISTS (SELECT FROM operations.tickets t WHERE t.ticket_id=target AND t.created_by=actor)
        OR EXISTS (SELECT FROM operations.tasks t WHERE t.ticket_id=target AND t.assigned_to=actor AND t.completed_at IS NULL)
        OR EXISTS (SELECT FROM operations.ticket_sources s JOIN docs.document_versions v USING (document_id,version_no)
                   WHERE s.ticket_id=target AND v.uploaded_by=actor)
    );
$$;

CREATE FUNCTION operations.discuss(target uuid, actor uuid, event_action text, body text) RETURNS boolean
LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE created_event bigint;
BEGIN
    PERFORM 1 FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    IF NOT FOUND OR NOT operations.can_discuss(target,actor)
       OR event_action NOT IN ('Commented','ClarificationRequested')
       OR coalesce(length(btrim(body)),0) NOT BETWEEN 1 AND 4000 THEN RETURN false; END IF;
    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    INSERT INTO operations.events (ticket_id,action,operation_id,details)
    VALUES (target,event_action,gen_random_uuid(),jsonb_build_object('reason',body)) RETURNING event_id INTO created_event;
    INSERT INTO operations.notifications (event_id,recipient_id)
    SELECT created_event,person.user_id FROM (
        SELECT t.created_by AS user_id FROM operations.tickets t WHERE t.ticket_id=target
        UNION SELECT t.assigned_to FROM operations.tasks t WHERE t.ticket_id=target AND t.completed_at IS NULL
        UNION SELECT v.uploaded_by FROM operations.ticket_sources s JOIN docs.document_versions v USING (document_id,version_no)
        WHERE s.ticket_id=target
    ) person WHERE person.user_id<>actor AND operations.can_discuss(target,person.user_id);
    RETURN true;
END $$;

REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA operations FROM PUBLIC;
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT EXECUTE ON FUNCTION operations.can_edit_ticket(uuid,uuid), operations.can_discuss(uuid,uuid),
            operations.add_assignment_event(uuid,uuid,text,uuid,uuid,text),
            operations.assign_task(uuid,uuid,int,uuid,text), operations.discuss(uuid,uuid,text,text) TO hayyiz_api;
    END IF;
END $$;


CREATE OR REPLACE FUNCTION operations.attach_proposal(target uuid, proposal uuid, actor uuid, source_document uuid,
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
           WHERE p.ticket_id=target AND (
               r.status='submitted' OR (r.status='draft' AND r.proposer_id=actor AND NOT EXISTS (
                   SELECT FROM operations.proposal_sources pinned JOIN docs.documents d USING (document_id)
                   WHERE pinned.request_id=r.request_id AND pinned.version_no<>d.last_version
               ))
           )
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
