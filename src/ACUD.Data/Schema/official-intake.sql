ALTER TABLE docs.documents DROP CONSTRAINT documents_context_check;
ALTER TABLE docs.documents ADD CONSTRAINT documents_context_check CHECK (context IN ('feature','message','planning'));

CREATE FUNCTION operations.covers(target uuid, actor uuid, permission text) RETURNS boolean
LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
    SELECT EXISTS (SELECT FROM operations.ticket_scopes s WHERE s.ticket_id=target)
        AND NOT EXISTS (
            SELECT FROM operations.ticket_scopes s
            JOIN operations.tickets t USING (ticket_id)
            WHERE s.ticket_id=target AND NOT EXISTS (
                SELECT FROM auth.effective_grants g
                WHERE g.user_id=actor AND g.layer_id=t.layer_id AND g.scope_id=s.scope_id AND g.action=permission
            )
        );
$$;

CREATE FUNCTION operations.can_open(target uuid, actor uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
    SELECT operations.covers(target, actor, 'View') AND EXISTS (
        SELECT FROM operations.tickets t WHERE t.ticket_id=target AND (
            operations.covers(target, actor, 'Review')
            OR (operations.covers(target, actor, 'ClaimTask') AND operations.covers(target, actor, 'ReadSource'))
            OR (t.source_type='planning' AND operations.covers(target,actor,'UploadPlanningSource')
                AND operations.covers(target,actor,'ReadSource'))
            OR (
                (t.created_by=actor OR EXISTS (
                    SELECT FROM operations.ticket_sources s
                    JOIN docs.document_versions v USING (document_id, version_no)
                    WHERE s.ticket_id=target AND v.uploaded_by=actor
                )) AND operations.covers(target, actor,
                    CASE WHEN t.source_type='planning' THEN 'UploadPlanningSource' ELSE 'UploadDocument' END)
            )
        )
    );
$$;

CREATE FUNCTION docs.can_open_feature_version(feature uuid, document uuid, source_version int, actor uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
    SELECT docs.feature_has_grant(feature, actor, 'View') AND COALESCE(
        (SELECT operations.can_open(s.ticket_id, actor) FROM operations.ticket_sources s
         WHERE s.document_id=document AND s.version_no=source_version),
        docs.can_read_legacy_feature_file(feature, actor)
    );
$$;

CREATE FUNCTION operations.register_source(
    target_document uuid, source_version int, actor uuid, operation uuid, source_reason text,
    feature uuid, target_layer text, requested_scope uuid, requested_features uuid[], requested_area public.geometry
) RETURNS uuid
LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    ticket uuid;
    predecessor uuid;
    event bigint;
    intake_scopes uuid[];
    feature_layer text;
    source_kind text;
    source_title text;
BEGIN
    IF NOT EXISTS (
        SELECT FROM docs.document_versions v WHERE v.document_id=target_document AND v.version_no=source_version
            AND v.uploaded_by=actor
    ) THEN RAISE EXCEPTION 'Source version is missing' USING ERRCODE='23503'; END IF;

    IF feature IS NOT NULL THEN
        source_kind := 'feature_document';
        SELECT f.layer_id INTO STRICT feature_layer FROM gis.feature_registry f
        JOIN docs.feature_documents d USING (feature_id)
        WHERE f.feature_id=feature AND d.document_id=target_document AND NOT f.archived;
        SELECT array_agg(s.scope_id ORDER BY s.scope_id) INTO intake_scopes
        FROM auth.feature_scopes s WHERE s.feature_id=feature AND EXISTS (
            SELECT FROM auth.effective_grants g WHERE g.scope_id=s.scope_id AND g.layer_id=feature_layer
                AND g.user_id=actor AND g.action='UploadDocument'
        ) AND EXISTS (
            SELECT FROM auth.effective_grants g WHERE g.scope_id=s.scope_id AND g.layer_id=feature_layer
                AND g.user_id=actor AND g.action='View'
        );
        requested_features := ARRAY[feature];
    ELSE
        source_kind := 'planning';
        feature_layer := target_layer;
        intake_scopes := ARRAY[requested_scope];
        IF NOT EXISTS (
            SELECT FROM auth.effective_grants g WHERE g.scope_id=requested_scope AND g.layer_id=target_layer
                AND g.user_id=actor AND g.action='UploadPlanningSource'
        ) OR NOT EXISTS (
            SELECT FROM auth.effective_grants g WHERE g.scope_id=requested_scope AND g.layer_id=target_layer
                AND g.user_id=actor AND g.action='View'
        ) OR EXISTS (
            SELECT FROM unnest(requested_features) item(feature_id) WHERE NOT EXISTS (
                SELECT FROM gis.feature_registry f JOIN auth.feature_scopes s USING (feature_id)
                WHERE f.feature_id=item.feature_id AND f.layer_id=target_layer AND NOT f.archived
                  AND s.scope_id=requested_scope
            )
        ) THEN RAISE EXCEPTION 'Planning scope is unavailable' USING ERRCODE='42501'; END IF;
    END IF;

    IF coalesce(cardinality(intake_scopes), 0)=0 OR intake_scopes[1] IS NULL THEN
        RAISE EXCEPTION 'Intake scope is unavailable' USING ERRCODE='42501';
    END IF;

    SELECT d.title INTO STRICT source_title FROM docs.documents d WHERE d.document_id=target_document;
    SELECT t.ticket_id INTO predecessor FROM operations.ticket_sources s
    JOIN operations.tickets t USING (ticket_id)
    WHERE s.document_id=target_document AND s.version_no<source_version
    ORDER BY s.version_no DESC LIMIT 1 FOR UPDATE OF t;

    IF predecessor IS NOT NULL AND EXISTS (
        SELECT FROM operations.tickets t WHERE t.ticket_id=predecessor AND t.layer_id=feature_layer
            AND t.status IN ('Incoming','Assigned','InProgress','AwaitingReview','Returned')
            AND (SELECT array_agg(s.scope_id ORDER BY s.scope_id)
                FROM operations.ticket_scopes s WHERE s.ticket_id=predecessor)=intake_scopes
    ) THEN
        ticket := predecessor;
        UPDATE operations.tickets SET updated_at=clock_timestamp(), revision=revision+1
        WHERE ticket_id=ticket;
    ELSE
        INSERT INTO operations.tickets (previous_ticket_id,source_type,layer_id,title,reason,created_by)
        VALUES (predecessor,source_kind,feature_layer,source_title,source_reason,actor)
        RETURNING ticket_id INTO ticket;
        INSERT INTO operations.ticket_scopes SELECT ticket, unnest(intake_scopes);
        INSERT INTO operations.tasks (ticket_id,stage) VALUES (ticket,'Edit');
    END IF;
    INSERT INTO operations.ticket_features SELECT ticket, unnest(requested_features) ON CONFLICT DO NOTHING;
    IF requested_area IS NOT NULL THEN
        INSERT INTO operations.ticket_areas (ticket_id,area) VALUES (ticket, requested_area)
        ON CONFLICT (ticket_id) DO UPDATE SET area=EXCLUDED.area;
    END IF;
    INSERT INTO operations.ticket_sources VALUES (ticket,target_document,source_version);
    PERFORM set_config('hayyiz.actor_id', actor::text, true);
    INSERT INTO operations.events (ticket_id,action,operation_id,details)
    VALUES (ticket,'SourceUploaded',operation,
        jsonb_build_object('documentId',target_document,'versionNo',source_version,'reason',source_reason))
    RETURNING event_id INTO event;
    INSERT INTO operations.notifications (event_id,recipient_id)
    SELECT event, candidate.user_id FROM (
        SELECT DISTINCT g.user_id FROM auth.effective_grants g
        WHERE g.layer_id=feature_layer AND g.scope_id=ANY(intake_scopes) AND g.action='ClaimTask'
    ) candidate
    WHERE candidate.user_id<>actor AND operations.can_open(ticket,candidate.user_id);
    RETURN ticket;
END $$;

CREATE FUNCTION operations.claim_task(target uuid, actor uuid) RETURNS boolean
LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    event bigint;
BEGIN
    PERFORM 1 FROM operations.tickets WHERE ticket_id=target FOR UPDATE;
    IF NOT operations.can_open(target,actor) OR NOT operations.covers(target,actor,'ClaimTask') THEN RETURN false; END IF;
    UPDATE operations.tasks SET assigned_to=actor, assigned_at=clock_timestamp()
    WHERE ticket_id=target AND stage='Edit' AND completed_at IS NULL AND (
        assigned_to IS NULL OR NOT operations.can_open(target,assigned_to)
        OR NOT operations.covers(target,assigned_to,'ClaimTask')
    );
    IF NOT FOUND THEN RETURN false; END IF;
    UPDATE operations.tickets SET status='Assigned', revision=revision+1, updated_at=clock_timestamp()
    WHERE ticket_id=target;
    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    INSERT INTO operations.events (ticket_id,action,operation_id)
    VALUES (target,'TaskClaimed',gen_random_uuid()) RETURNING event_id INTO event;
    INSERT INTO operations.notifications (event_id,recipient_id)
    SELECT event,t.created_by FROM operations.tickets t
    WHERE t.ticket_id=target AND t.created_by<>actor AND operations.can_open(target,t.created_by);
    RETURN true;
END $$;

INSERT INTO docs.mirror_roots (root_id,storage_mode,label) VALUES ('local-development','FileSystem','Local development');

REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA operations FROM PUBLIC;
REVOKE ALL ON FUNCTION docs.can_open_feature_version(uuid,uuid,int,uuid) FROM PUBLIC;

DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT USAGE ON SCHEMA operations TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION docs.can_open_feature_version(uuid,uuid,int,uuid) TO hayyiz_api;
        GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA operations TO hayyiz_api;
        GRANT SELECT ON ALL TABLES IN SCHEMA operations TO hayyiz_api;
        GRANT INSERT ON operations.tickets, operations.ticket_scopes, operations.ticket_features, operations.ticket_areas,
            operations.tasks, operations.ticket_sources, operations.events, operations.notifications,
            operations.intake_requests TO hayyiz_api;
        GRANT UPDATE (updated_at,revision,status) ON operations.tickets TO hayyiz_api;
        GRANT UPDATE (area) ON operations.ticket_areas TO hayyiz_api;
        GRANT UPDATE (assigned_to,assigned_at) ON operations.tasks TO hayyiz_api;
        GRANT UPDATE (read_at) ON operations.notifications TO hayyiz_api;
        GRANT USAGE ON ALL SEQUENCES IN SCHEMA operations TO hayyiz_api;
        GRANT SELECT ON docs.mirror_roots, docs.mirror_destinations, docs.mirror_folder_names,
            docs.mirror_document_names, docs.share_copies TO hayyiz_api;
        GRANT INSERT ON docs.mirror_folder_names, docs.mirror_document_names, docs.share_copies TO hayyiz_api;
        GRANT UPDATE (status,attempts,next_attempt_at,lease_token,lease_until,last_checked_at,
            verified_at,verified_hash,last_error) ON docs.share_copies TO hayyiz_api;
    END IF;
END $$;
