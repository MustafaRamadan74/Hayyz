CREATE TABLE operations.removals (
    request_id uuid PRIMARY KEY REFERENCES review.change_requests,
    plan_hash bytea NOT NULL CHECK (octet_length(plan_hash)=32),
    requested_by uuid NOT NULL REFERENCES auth.users ("Id"),
    requested_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    technical_by uuid REFERENCES auth.users ("Id"),
    technical_at timestamptz,
    technical_reason text,
    decided_by uuid REFERENCES auth.users ("Id"),
    decided_at timestamptz,
    decision text CHECK (decision IN ('Approved','Rejected')),
    decision_reason text,
    archived_at timestamptz,
    restored_by uuid REFERENCES auth.users ("Id"),
    restored_at timestamptz,
    restore_reason text,
    CHECK (requested_by IS DISTINCT FROM technical_by AND requested_by IS DISTINCT FROM decided_by),
    CHECK ((technical_by IS NULL)=(technical_at IS NULL)),
    CHECK ((decided_by IS NULL AND decided_at IS NULL AND decision IS NULL)
        OR (decided_by IS NOT NULL AND decided_at IS NOT NULL AND decision IS NOT NULL
            AND nullif(btrim(decision_reason),'') IS NOT NULL)),
    CHECK ((restored_by IS NULL)=(restored_at IS NULL))
);

CREATE TABLE operations.archive_entries (
    request_id uuid NOT NULL REFERENCES operations.removals,
    entity_kind text NOT NULL CHECK (entity_kind IN ('Feature','SheetLink')),
    feature_id uuid NOT NULL REFERENCES gis.feature_registry,
    snapshot_key text NOT NULL,
    schema_version int NOT NULL DEFAULT 1 CHECK (schema_version>0),
    snapshot jsonb NOT NULL CHECK (jsonb_typeof(snapshot)='object'),
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (request_id,entity_kind,feature_id,snapshot_key)
);

CREATE FUNCTION operations.removal_items(proposal uuid) RETURNS TABLE(item_id uuid,layer_id text)
LANGUAGE sql STABLE SET search_path=pg_catalog, pg_temp AS $$
    SELECT i.item_id,i.layer_id FROM review.change_items i LEFT JOIN review.base_versions b USING (item_id)
    WHERE i.request_id=proposal AND i.feature_id IS NOT NULL AND (
        i.operation='archive' OR (i.proposed_sheet_row_ids IS NOT NULL AND EXISTS (
            SELECT unnest(b.sheet_row_ids) EXCEPT SELECT unnest(i.proposed_sheet_row_ids)
        ))
    );
$$;

CREATE FUNCTION operations.removal_plan(proposal uuid) RETURNS bytea
LANGUAGE sql STABLE SET search_path=pg_catalog, pg_temp AS $$
    SELECT sha256(convert_to(coalesce(jsonb_agg(jsonb_build_array(
        i.item_id,i.layer_id,i.feature_id,i.base_version,i.operation,i.proposed_values,
        encode(public.ST_AsEWKB(i.proposed_shape),'hex'),i.proposed_sheet_row_ids,b.sheet_row_ids
    ) ORDER BY i.item_id),'[]'::jsonb)::text,'UTF8'))
    FROM review.change_items i LEFT JOIN review.base_versions b USING (item_id) WHERE i.request_id=proposal;
$$;

CREATE FUNCTION operations.prepare_removal(proposal uuid) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
BEGIN
    IF NOT EXISTS (SELECT FROM operations.removal_items(proposal)) THEN RETURN false; END IF;
    INSERT INTO operations.removals (request_id,plan_hash,requested_by)
    SELECT r.request_id,operations.removal_plan(r.request_id),r.proposer_id
    FROM review.change_requests r WHERE r.request_id=proposal AND r.status='submitted'
    ON CONFLICT (request_id) DO NOTHING;
    RETURN FOUND OR EXISTS (SELECT FROM operations.removals WHERE request_id=proposal);
END $$;

CREATE FUNCTION operations.after_submit_for_removal() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
BEGIN
    IF NEW.status='submitted' AND OLD.status='draft' THEN PERFORM operations.prepare_removal(NEW.request_id); END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER register_gis_removal AFTER UPDATE OF status ON review.change_requests
FOR EACH ROW EXECUTE FUNCTION operations.after_submit_for_removal();

CREATE FUNCTION operations.can_administer_removal(proposal uuid, actor uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog, pg_temp AS $$
    SELECT EXISTS (SELECT FROM operations.removal_items(proposal))
        AND NOT EXISTS (
            SELECT FROM operations.removal_items(proposal) i
            JOIN review.change_requests r ON r.request_id=proposal
            WHERE NOT EXISTS (
                SELECT FROM auth.effective_grants g WHERE g.user_id=actor AND g.layer_id=i.layer_id
                    AND g.scope_id=r.scope_id AND g.action='DecideRemoval'
            )
        );
$$;

CREATE FUNCTION operations.record_removal_decision(proposal uuid, actor uuid, approved boolean, explanation text)
RETURNS boolean LANGUAGE plpgsql SET search_path=pg_catalog, pg_temp AS $$
BEGIN
    PERFORM 1 FROM review.change_requests WHERE request_id=proposal AND status='submitted' FOR UPDATE;
    IF NOT FOUND OR NOT operations.can_administer_removal(proposal,actor) THEN RETURN false; END IF;
    UPDATE operations.removals SET decided_by=actor,decided_at=clock_timestamp(),
        decision=CASE WHEN approved THEN 'Approved' ELSE 'Rejected' END,decision_reason=explanation
    WHERE request_id=proposal AND requested_by<>actor AND decision IS NULL
        AND plan_hash=operations.removal_plan(proposal);
    RETURN FOUND;
END $$;

CREATE FUNCTION operations.note_technical_removal(proposal uuid, actor uuid, explanation text) RETURNS text
LANGUAGE plpgsql SET search_path=pg_catalog, pg_temp AS $$
DECLARE entry operations.removals%ROWTYPE;
BEGIN
    IF NOT operations.prepare_removal(proposal) THEN RETURN 'Unneeded'; END IF;
    IF NOT review.request_access(proposal,actor) OR NOT EXISTS (
        SELECT FROM review.change_requests r WHERE r.request_id=proposal AND r.status='submitted' AND r.proposer_id<>actor
    ) OR EXISTS (
        SELECT FROM review.change_items i JOIN review.change_requests r USING (request_id)
        WHERE r.request_id=proposal AND NOT EXISTS (
            SELECT FROM auth.effective_grants g WHERE g.user_id=actor AND g.layer_id=i.layer_id
                AND g.scope_id=r.scope_id AND g.action='Review'
        )
    ) THEN RAISE EXCEPTION 'A scoped reviewer is required' USING ERRCODE='42501'; END IF;
    SELECT * INTO STRICT entry FROM operations.removals WHERE request_id=proposal FOR UPDATE;
    IF entry.decision='Rejected' THEN RETURN 'Rejected'; END IF;
    IF entry.plan_hash<>operations.removal_plan(proposal) THEN RETURN 'Stale'; END IF;
    IF EXISTS (
        SELECT FROM review.change_items i JOIN gis.feature_registry f USING (feature_id)
        WHERE i.request_id=proposal AND (f.version<>i.base_version OR f.archived)
    ) THEN RETURN 'Stale'; END IF;
    IF entry.technical_by IS NULL THEN
        UPDATE operations.removals SET technical_by=actor,technical_at=clock_timestamp(),technical_reason=explanation
        WHERE request_id=proposal;
        UPDATE operations.tickets SET status='AwaitingRemoval',revision=revision+1,updated_at=clock_timestamp()
        WHERE ticket_id=(SELECT ticket_id FROM operations.ticket_proposals WHERE request_id=proposal);
    END IF;
    RETURN CASE WHEN entry.decision='Approved' THEN 'Ready' ELSE 'Pending' END;
END $$;

CREATE FUNCTION operations.archive_review_sources(proposal uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
BEGIN
    IF NOT EXISTS (SELECT FROM operations.removal_items(proposal)) THEN RETURN; END IF;
    IF NOT EXISTS (
        SELECT FROM operations.removals r WHERE r.request_id=proposal AND r.technical_by IS NOT NULL
           AND r.decision='Approved' AND r.archived_at IS NULL AND r.plan_hash=operations.removal_plan(proposal)
    ) THEN RAISE EXCEPTION 'The removal needs an approved current plan' USING ERRCODE='23514'; END IF;

    INSERT INTO operations.archive_entries (request_id,entity_kind,feature_id,snapshot_key,snapshot)
    SELECT proposal,'Feature',i.feature_id,'entity',jsonb_build_object(
        'layerId',i.layer_id,'baseVersion',i.base_version,'attributes',b.values_snapshot,
        'shapeEwkb',encode(public.ST_AsEWKB(b.shape_snapshot),'hex'),
        'scopeIds',(SELECT jsonb_agg(s.scope_id) FROM auth.feature_scopes s WHERE s.feature_id=i.feature_id),
        'sheetRows',b.sheet_row_ids,
        'documentVersions',(SELECT jsonb_agg(jsonb_build_array(d.document_id,v.version_no,encode(v.sha256,'hex')))
            FROM docs.feature_documents d JOIN docs.document_versions v USING (document_id)
            WHERE d.feature_id=i.feature_id)
    )
    FROM review.change_items i JOIN review.base_versions b USING (item_id)
    WHERE i.request_id=proposal AND i.operation='archive';

    INSERT INTO operations.archive_entries (request_id,entity_kind,feature_id,snapshot_key,snapshot)
    SELECT proposal,'SheetLink',i.feature_id,sheet.sheet_row_id::text,to_jsonb(link)
    FROM review.change_items i JOIN review.base_versions b USING (item_id)
    CROSS JOIN LATERAL (SELECT unnest(b.sheet_row_ids) AS sheet_row_id EXCEPT SELECT unnest(i.proposed_sheet_row_ids)) sheet
    JOIN records.feature_sheet_rows link ON link.feature_id=i.feature_id AND link.sheet_row_id=sheet.sheet_row_id
    WHERE i.request_id=proposal AND i.proposed_sheet_row_ids IS NOT NULL;
    UPDATE operations.removals SET archived_at=clock_timestamp() WHERE request_id=proposal;
END $$;

CREATE FUNCTION operations.guard_feature_archive() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
BEGIN
    IF NEW.archived AND NOT OLD.archived AND NOT EXISTS (
        SELECT FROM operations.archive_entries a
        JOIN operations.removals r USING (request_id)
        JOIN review.change_requests review_request USING (request_id)
        WHERE a.entity_kind='Feature' AND a.feature_id=NEW.feature_id
            AND (a.snapshot->>'baseVersion')::bigint=OLD.version
            AND r.decision='Approved' AND r.archived_at IS NOT NULL
            AND review_request.status='submitted'
    ) THEN RAISE EXCEPTION 'An approved removal plan is required' USING ERRCODE='23514'; END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER require_feature_archive BEFORE UPDATE OF archived ON gis.feature_registry
FOR EACH ROW EXECUTE FUNCTION operations.guard_feature_archive();

CREATE FUNCTION operations.restore_removal(proposal uuid, actor uuid, explanation text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $$
BEGIN
    PERFORM 1 FROM operations.removals WHERE request_id=proposal AND archived_at IS NOT NULL AND restored_at IS NULL FOR UPDATE;
    IF NOT FOUND OR NOT operations.can_administer_removal(proposal,actor)
       OR EXISTS (SELECT FROM review.feature_lineage WHERE request_id=proposal)
       OR EXISTS (SELECT FROM operations.archive_entries WHERE request_id=proposal AND entity_kind<>'Feature')
        THEN RETURN false; END IF;
    PERFORM f.feature_id FROM gis.feature_registry f JOIN operations.archive_entries a USING (feature_id)
    WHERE a.request_id=proposal ORDER BY f.feature_id FOR UPDATE OF f;
    IF EXISTS (
        SELECT FROM operations.archive_entries a JOIN gis.feature_registry f USING (feature_id)
        WHERE a.request_id=proposal AND (NOT f.archived OR f.version<>(a.snapshot->>'baseVersion')::bigint+1)
    ) THEN RETURN false; END IF;
    IF EXISTS (
        SELECT FROM operations.archive_entries a
        JOIN catalog.feature_read existing ON existing.layer_id=a.snapshot->>'layerId'
        JOIN gis.feature_registry active ON active.feature_id=existing.feature_id AND NOT active.archived
        WHERE a.request_id=proposal AND a.snapshot->>'shapeEwkb' IS NOT NULL
            AND public.ST_Intersects(existing.shape,public.ST_GeomFromEWKB(decode(a.snapshot->>'shapeEwkb','hex')))
            AND public.ST_Area(public.ST_Intersection(existing.shape,
                public.ST_GeomFromEWKB(decode(a.snapshot->>'shapeEwkb','hex'))))>0.000001
    ) THEN RETURN false; END IF;
    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    UPDATE gis.feature_registry f SET archived=false,version=f.version+1
    FROM operations.archive_entries a WHERE a.request_id=proposal AND a.feature_id=f.feature_id;
    UPDATE operations.removals SET restored_by=actor,restored_at=clock_timestamp(),restore_reason=explanation
    WHERE request_id=proposal;
    RETURN true;
END $$;

REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA operations FROM PUBLIC;
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA operations TO hayyiz_api;
        GRANT SELECT ON operations.removals TO hayyiz_api;
        GRANT UPDATE (technical_by,technical_at,technical_reason,decided_by,decided_at,decision,decision_reason)
            ON operations.removals TO hayyiz_api;
    END IF;
END $$;
