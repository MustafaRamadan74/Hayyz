CREATE TABLE review.draft_snapshots (
    snapshot_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    request_id uuid NOT NULL REFERENCES review.change_requests,
    parent_id bigint,
    revision int NOT NULL,
    operation_id uuid NOT NULL DEFAULT gen_random_uuid() UNIQUE,
    actor_id uuid NOT NULL REFERENCES auth.users ("Id"),
    actor_name text NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    items jsonb NOT NULL CHECK (jsonb_typeof(items)='array'),
    spatial_operation text,
    spatial_details jsonb,
    abandoned boolean NOT NULL DEFAULT false,
    UNIQUE (request_id,snapshot_id),
    UNIQUE (request_id,revision),
    FOREIGN KEY (request_id,parent_id) REFERENCES review.draft_snapshots(request_id,snapshot_id),
    CHECK ((spatial_operation IS NULL)=(spatial_details IS NULL))
);
CREATE UNIQUE INDEX draft_snapshot_active_child ON review.draft_snapshots (request_id,parent_id)
    NULLS NOT DISTINCT WHERE NOT abandoned;

CREATE TABLE review.draft_cursors (
    request_id uuid PRIMARY KEY REFERENCES review.change_requests,
    snapshot_id bigint NOT NULL,
    FOREIGN KEY (request_id,snapshot_id) REFERENCES review.draft_snapshots(request_id,snapshot_id)
);

CREATE TABLE review.draft_navigation (
    operation_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    request_id uuid NOT NULL REFERENCES review.change_requests,
    from_id bigint NOT NULL,
    to_id bigint NOT NULL,
    action text NOT NULL CHECK (action IN ('Undo','Redo')),
    actor_id uuid NOT NULL REFERENCES auth.users ("Id"),
    actor_name text NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    FOREIGN KEY (request_id,from_id) REFERENCES review.draft_snapshots(request_id,snapshot_id),
    FOREIGN KEY (request_id,to_id) REFERENCES review.draft_snapshots(request_id,snapshot_id),
    CHECK (from_id<>to_id)
);
CREATE INDEX draft_navigation_history ON review.draft_navigation (request_id, recorded_at);

CREATE FUNCTION review.snapshot_draft(target uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
DECLARE
    request review.change_requests%ROWTYPE;
    prior bigint;
    saved bigint;
    author uuid := nullif(current_setting('hayyiz.actor_id',true),'')::uuid;
    author_name text;
BEGIN
    SELECT * INTO STRICT request FROM review.change_requests WHERE request_id=target FOR UPDATE;
    IF request.status<>'draft' OR author IS DISTINCT FROM request.proposer_id THEN
        RAISE EXCEPTION 'The draft owner is required for history' USING ERRCODE='42501';
    END IF;
    SELECT u."UserName" INTO STRICT author_name FROM auth.users u WHERE u."Id"=author AND u."IsActive";
    IF EXISTS (SELECT FROM review.draft_snapshots WHERE request_id=target AND revision=request.revision) THEN RETURN; END IF;
    SELECT snapshot_id INTO prior FROM review.draft_cursors WHERE request_id=target;
    UPDATE review.draft_snapshots SET abandoned=true
    WHERE request_id=target AND parent_id=prior AND NOT abandoned;
    INSERT INTO review.draft_snapshots (request_id,parent_id,revision,actor_id,actor_name,items,spatial_operation,spatial_details)
    SELECT target,prior,request.revision,author,author_name,
       coalesce((
          SELECT jsonb_agg(jsonb_build_object(
             'item_id',i.item_id,'layer_id',i.layer_id,'feature_id',i.feature_id,'base_version',i.base_version,
             'operation',i.operation,'proposed_values',i.proposed_values,
             'shape',encode(public.ST_AsEWKB(i.proposed_shape),'hex'),
             'proposed_sheet_row_ids',i.proposed_sheet_row_ids) ORDER BY i.item_id)
          FROM review.change_items i WHERE i.request_id=target
       ),'[]'::jsonb),s.operation,s.details
    FROM review.change_requests r LEFT JOIN review.spatial_edits s USING (request_id)
    WHERE r.request_id=target RETURNING snapshot_id INTO saved;
    INSERT INTO review.draft_cursors VALUES (target,saved)
    ON CONFLICT (request_id) DO UPDATE SET snapshot_id=EXCLUDED.snapshot_id;
END $$;

CREATE FUNCTION review.capture_draft_revision() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog, pg_temp AS $$
BEGIN
    IF NEW.revision<>OLD.revision AND NEW.status='draft'
        AND coalesce(current_setting('acud.draft_navigation',true),'')<>'1' THEN
        PERFORM review.snapshot_draft(NEW.request_id);
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER capture_draft_revision AFTER UPDATE OF revision ON review.change_requests
FOR EACH ROW EXECUTE FUNCTION review.capture_draft_revision();

CREATE FUNCTION review.navigate_draft(target uuid, actor uuid, expected int, redo boolean) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
DECLARE
    request review.change_requests%ROWTYPE;
    source bigint;
    destination review.draft_snapshots%ROWTYPE;
    author_name text;
BEGIN
    SELECT * INTO request FROM review.change_requests WHERE request_id=target FOR UPDATE;
    IF NOT FOUND OR request.status<>'draft' OR request.revision<>expected OR request.proposer_id<>actor
       OR NOT review.request_access(target,actor) THEN RETURN false; END IF;
    SELECT u."UserName" INTO author_name FROM auth.users u WHERE u."Id"=actor AND u."IsActive";
    IF NOT FOUND THEN RETURN false; END IF;
    SELECT c.snapshot_id INTO source FROM review.draft_cursors c WHERE c.request_id=target;
    IF redo THEN
        SELECT * INTO destination FROM review.draft_snapshots s
        WHERE s.request_id=target AND s.parent_id=source AND NOT s.abandoned;
    ELSE
        SELECT prior.* INTO destination FROM review.draft_snapshots current_snapshot
        JOIN review.draft_snapshots prior ON prior.request_id=current_snapshot.request_id
            AND prior.snapshot_id=current_snapshot.parent_id
        WHERE current_snapshot.request_id=target AND current_snapshot.snapshot_id=source;
    END IF;
    IF NOT FOUND THEN RETURN false; END IF;
    IF EXISTS (
        SELECT FROM jsonb_to_recordset(destination.items) AS i(layer_id text,feature_id uuid,base_version bigint)
        WHERE NOT EXISTS (SELECT FROM auth.effective_grants g WHERE g.scope_id=request.scope_id
                AND g.layer_id=i.layer_id AND g.user_id=actor AND g.action='ProposeEdit')
            OR (i.feature_id IS NOT NULL AND NOT EXISTS (
                SELECT FROM gis.feature_registry f JOIN auth.feature_scopes s USING (feature_id)
                WHERE f.feature_id=i.feature_id AND f.version=i.base_version AND NOT f.archived
                    AND s.scope_id=request.scope_id
            ))
    ) THEN RETURN false; END IF;

    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    DELETE FROM review.base_versions b USING review.change_items i WHERE b.item_id=i.item_id AND i.request_id=target;
    DELETE FROM review.change_items WHERE request_id=target;
    INSERT INTO review.change_items
        (item_id,request_id,layer_id,feature_id,base_version,operation,proposed_values,proposed_shape,proposed_sheet_row_ids)
    SELECT i.item_id,target,i.layer_id,i.feature_id,i.base_version,i.operation,i.proposed_values,
        public.ST_GeomFromEWKB(decode(i.shape,'hex')),i.proposed_sheet_row_ids
    FROM jsonb_to_recordset(destination.items) AS i(item_id uuid,layer_id text,feature_id uuid,base_version bigint,
        operation text,proposed_values jsonb,shape text,proposed_sheet_row_ids uuid[]);
    IF destination.spatial_operation IS NULL THEN
        DELETE FROM review.spatial_edits WHERE request_id=target;
    ELSE
        INSERT INTO review.spatial_edits (request_id,operation,details)
        VALUES (target,destination.spatial_operation,destination.spatial_details)
        ON CONFLICT (request_id) DO UPDATE SET operation=EXCLUDED.operation,details=EXCLUDED.details;
    END IF;
    UPDATE review.draft_cursors SET snapshot_id=destination.snapshot_id WHERE request_id=target;
    INSERT INTO review.draft_navigation (request_id,from_id,to_id,action,actor_id,actor_name)
    VALUES (target,source,destination.snapshot_id,CASE WHEN redo THEN 'Redo' ELSE 'Undo' END,actor,author_name);
    PERFORM set_config('acud.draft_navigation','1',true);
    UPDATE review.change_requests SET revision=revision+1 WHERE request_id=target;
    PERFORM set_config('acud.draft_navigation','',true);
    RETURN true;
END $$;

REVOKE ALL ON FUNCTION review.snapshot_draft(uuid), review.navigate_draft(uuid,uuid,int,boolean) FROM PUBLIC;
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT SELECT (request_id,snapshot_id,parent_id,abandoned) ON review.draft_snapshots TO hayyiz_api;
        GRANT SELECT ON review.draft_cursors TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION review.snapshot_draft(uuid), review.navigate_draft(uuid,uuid,int,boolean) TO hayyiz_api;
    END IF;
END $$;
