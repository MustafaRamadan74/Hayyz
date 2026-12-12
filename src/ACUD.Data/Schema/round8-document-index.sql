CREATE TABLE docs.document_text_jobs (
    document_id uuid NOT NULL,
    version_no integer NOT NULL,
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','indexed','unreadable')),
    available_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    lease uuid,
    PRIMARY KEY (document_id,version_no),
    FOREIGN KEY (document_id,version_no) REFERENCES docs.document_versions(document_id,version_no) ON DELETE CASCADE
);

-- Restore the baseline domain values needed by the new inventory.
INSERT INTO ref.primary_use(code,label) VALUES
    (15,'صناعي'),(24,'استعمالات ذات طبيعة خاصة'),(999,'غير معلوم')
ON CONFLICT (code) DO NOTHING;

CREATE INDEX document_text_jobs_pending ON docs.document_text_jobs (available_at,document_id,version_no)
    WHERE status='pending';

CREATE TABLE docs.document_text_index (
    document_id uuid NOT NULL,
    version_no integer NOT NULL,
    page_number integer NOT NULL CHECK (page_number > 0),
    page_label text,
    extracted_text text NOT NULL,
    tsv tsvector GENERATED ALWAYS AS (to_tsvector('simple'::regconfig,left(extracted_text,250000))) STORED,
    PRIMARY KEY (document_id,version_no,page_number),
    FOREIGN KEY (document_id,version_no) REFERENCES docs.document_versions(document_id,version_no) ON DELETE CASCADE
);

CREATE INDEX document_text_search ON docs.document_text_index USING gin (tsv);
CREATE INDEX document_text_trigram ON docs.document_text_index USING gin (left(extracted_text,250000) public.gin_trgm_ops);

CREATE FUNCTION docs.enqueue_document_text() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,docs AS $$
BEGIN
    IF NEW.original_filename ~* '\.(pdf|docx|xlsx|xls|csv|txt|json|geojson)$' THEN
        INSERT INTO docs.document_text_jobs(document_id,version_no) VALUES (NEW.document_id,NEW.version_no)
        ON CONFLICT DO NOTHING;
    END IF;
    RETURN NEW;
END;
$$;
REVOKE ALL ON FUNCTION docs.enqueue_document_text() FROM PUBLIC;

CREATE TRIGGER enqueue_document_text AFTER INSERT ON docs.document_versions
FOR EACH ROW EXECUTE FUNCTION docs.enqueue_document_text();

INSERT INTO docs.document_text_jobs(document_id,version_no)
SELECT document_id,version_no FROM docs.document_versions
WHERE original_filename ~* '\.(pdf|docx|xlsx|xls|csv|txt|json|geojson)$'
ON CONFLICT DO NOTHING;

GRANT SELECT, UPDATE ON docs.document_text_jobs TO hayyiz_api;
GRANT SELECT, INSERT ON docs.document_text_index TO hayyiz_api;

CREATE OR REPLACE FUNCTION spatial.reshape(shape public.geometry, sketch public.geometry, part integer, direction text, tolerance double precision)
RETURNS TABLE(proposed public.geometry, snaps jsonb) LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE
    boundary public.geometry := public.ST_ExteriorRing(public.ST_GeometryN(shape,part+1));
    anchors public.geometry;
    start_fraction double precision;
    end_fraction double precision;
    from_point public.geometry;
    to_point public.geometry;
    anchor_from public.geometry;
    anchor_to public.geometry;
    kept_arc public.geometry;
    stitched public.geometry;
BEGIN
    IF boundary IS NULL OR NOT public.ST_IsSimple(sketch) THEN
        RAISE EXCEPTION 'Reshape needs a simple line and a valid exterior ring.' USING ERRCODE='22023';
    END IF;
    IF NOT public.ST_DWithin(boundary,public.ST_StartPoint(sketch),tolerance)
        OR NOT public.ST_DWithin(boundary,public.ST_EndPoint(sketch),tolerance) THEN
        anchors := public.ST_Intersection(boundary,sketch);
        IF NOT public.ST_IsEmpty(public.ST_CollectionExtract(anchors,2)) THEN
            RAISE EXCEPTION 'The reshape line overlaps the existing boundary.' USING ERRCODE='22023';
        END IF;
        SELECT min(fraction),max(fraction) INTO start_fraction,end_fraction
        FROM (
            SELECT public.ST_LineLocatePoint(sketch,point.geom) AS fraction
            FROM public.ST_Dump(public.ST_CollectionExtract(anchors,1)) point
        ) positions;
        IF start_fraction IS NULL OR end_fraction<=start_fraction THEN
            RAISE EXCEPTION 'The reshape line must meet the selected boundary at two distinct points.' USING ERRCODE='22023';
        END IF;
        sketch := public.ST_LineSubstring(sketch,start_fraction,end_fraction);
    END IF;
    from_point := public.ST_StartPoint(sketch);
    to_point := public.ST_EndPoint(sketch);
    start_fraction := public.ST_LineLocatePoint(boundary,from_point);
    end_fraction := public.ST_LineLocatePoint(boundary,to_point);
    anchor_from := public.ST_LineInterpolatePoint(boundary,start_fraction);
    anchor_to := public.ST_LineInterpolatePoint(boundary,end_fraction);
    IF public.ST_Equals(anchor_from,anchor_to) THEN
        RAISE EXCEPTION 'Reshape endpoints must anchor at different positions.' USING ERRCODE='22023';
    END IF;
    sketch := public.ST_SetPoint(public.ST_SetPoint(sketch,0,anchor_from),public.ST_NPoints(sketch)-1,anchor_to);
    IF direction='forward' THEN
        kept_arc := spatial.ring_arc(boundary,end_fraction,start_fraction);
    ELSE
        sketch := public.ST_Reverse(sketch);
        kept_arc := spatial.ring_arc(boundary,start_fraction,end_fraction);
    END IF;
    kept_arc := public.ST_SetPoint(kept_arc,0,public.ST_EndPoint(sketch));
    kept_arc := public.ST_SetPoint(kept_arc,public.ST_NPoints(kept_arc)-1,public.ST_StartPoint(sketch));
    stitched := public.ST_RemoveRepeatedPoints(public.ST_MakeLine(sketch,kept_arc));
    proposed := spatial.replace_polygon_ring(shape,part,0,stitched);
    snaps := jsonb_build_array(
        jsonb_build_object('source',spatial.point_json(from_point),'target',spatial.point_json(anchor_from),
            'distanceMetres',public.ST_Distance(from_point,anchor_from),'toleranceMetres',tolerance,'mode','edge'),
        jsonb_build_object('source',spatial.point_json(to_point),'target',spatial.point_json(anchor_to),
            'distanceMetres',public.ST_Distance(to_point,anchor_to),'toleranceMetres',tolerance,'mode','edge'));
    RETURN NEXT;
END;
$$;
REVOKE ALL ON FUNCTION spatial.reshape(public.geometry,public.geometry,integer,text,double precision) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION spatial.reshape(public.geometry,public.geometry,integer,text,double precision) TO hayyiz_api;

CREATE FUNCTION review.is_gis_reviewer(actor uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,pg_temp AS $$
    SELECT EXISTS (SELECT FROM auth.users u JOIN auth.user_roles ur ON ur."UserId"=u."Id"
        JOIN auth.roles r ON r."Id"=ur."RoleId"
        WHERE u."Id"=actor AND u."IsActive" AND r."NormalizedName"='GIS REVIEWER');
$$;
REVOKE ALL ON FUNCTION review.is_gis_reviewer(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION review.is_gis_reviewer(uuid) TO hayyiz_api;

DELETE FROM auth.role_actions a USING auth.roles r
WHERE a.role_id=r."Id" AND r."NormalizedName"='SYSTEM ADMINISTRATOR' AND a.action='Review';

CREATE FUNCTION operations.queue_planning_review(target uuid, actor uuid, doc uuid, version int, reason text)
RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
BEGIN
    PERFORM FROM operations.tickets t JOIN operations.ticket_sources s USING(ticket_id)
    JOIN docs.document_versions v USING(document_id,version_no)
    WHERE t.ticket_id=target AND t.source_type='planning' AND s.document_id=doc AND s.version_no=version
        AND v.uploaded_by=actor AND operations.covers(t.ticket_id,actor,'UploadPlanningSource')
    FOR UPDATE OF t;
    IF NOT FOUND THEN RAISE EXCEPTION 'Planning submission is outside the upload scope' USING ERRCODE='42501'; END IF;

    INSERT INTO operations.document_reviews(ticket_id,document_id,version_no,submitted_by,submit_reason)
    VALUES (target,doc,version,actor,reason)
    ON CONFLICT (ticket_id) WHERE decision IS NULL DO UPDATE
        SET document_id=excluded.document_id,version_no=excluded.version_no,submitted_by=excluded.submitted_by,
            submit_reason=excluded.submit_reason,submitted_at=clock_timestamp();
    UPDATE operations.tasks SET completed_at=clock_timestamp() WHERE ticket_id=target AND completed_at IS NULL AND stage<>'Review';
    INSERT INTO operations.tasks(ticket_id,stage) SELECT target,'Review'
        WHERE NOT EXISTS (SELECT FROM operations.tasks WHERE ticket_id=target AND completed_at IS NULL AND stage='Review');
    UPDATE operations.tickets SET status='AwaitingReview',revision=revision+1,updated_at=clock_timestamp() WHERE ticket_id=target;
    PERFORM operations.append_event(target,actor,'Submitted',jsonb_build_object('documentId',doc,'versionNo',version,'reason',reason));
END;
$$;
REVOKE ALL ON FUNCTION operations.queue_planning_review(uuid,uuid,uuid,int,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION operations.queue_planning_review(uuid,uuid,uuid,int,text) TO hayyiz_api;
