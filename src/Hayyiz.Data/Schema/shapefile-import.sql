
ALTER TABLE imports.jobs
    ADD COLUMN scope_id uuid REFERENCES auth.scopes,
    ADD COLUMN authority_layer_id text REFERENCES catalog.layers,
    ADD COLUMN layer_key text,
    ADD COLUMN source_encoding text,
    ADD COLUMN geometry_type text,
    ADD COLUMN source_total integer CHECK (source_total BETWEEN 1 AND 1000),
    ADD COLUMN dropped_dimensions boolean NOT NULL DEFAULT false,
    ADD COLUMN preview_revision integer NOT NULL DEFAULT 1 CHECK (preview_revision > 0),
    ADD COLUMN configured boolean NOT NULL DEFAULT false,
    ADD COLUMN key_field text,
    ADD COLUMN label_field text,
    ADD COLUMN stroke text CHECK (stroke ~ '^#[0-9a-fA-F]{6}$'),
    ADD COLUMN inherit_readers boolean NOT NULL DEFAULT false,
    ADD COLUMN replaces_job_id uuid REFERENCES imports.jobs,
    ADD COLUMN source_fields jsonb NOT NULL DEFAULT '[]',
    ADD CHECK ((scope_id IS NULL) = (authority_layer_id IS NULL));

ALTER TABLE imports.staged_features
    ADD COLUMN source_shape public.geometry(Geometry,22992),
    ADD COLUMN source_issue text,
    ADD COLUMN row_fingerprint bytea;

CREATE TABLE imports.published_features (
    job_id uuid NOT NULL REFERENCES imports.jobs,
    source_row bigint NOT NULL,
    feature_id uuid NOT NULL UNIQUE REFERENCES gis.feature_registry,
    layer_id text NOT NULL REFERENCES catalog.layers,
    scope_id uuid NOT NULL REFERENCES auth.scopes,
    row_fingerprint bytea NOT NULL,
    PRIMARY KEY (job_id,source_row),
    FOREIGN KEY (job_id,source_row) REFERENCES imports.staged_features,
    UNIQUE (layer_id,scope_id,row_fingerprint)
);

CREATE TABLE imports.physical_layers (
    layer_id text PRIMARY KEY REFERENCES catalog.layers,
    label_field text
);

ALTER VIEW catalog.feature_read RENAME TO baseline_feature_read;
CREATE VIEW catalog.imported_feature_read AS
    SELECT NULL::uuid AS feature_id, NULL::text AS layer_id, NULL::integer AS "OBJECTID",
        NULL::text AS label,NULL::text AS district,NULL::text AS project,NULL::public.geometry AS shape,
        NULL::jsonb AS attributes WHERE false;

CREATE VIEW catalog.feature_read AS
    SELECT * FROM catalog.baseline_feature_read UNION ALL SELECT * FROM catalog.imported_feature_read;

CREATE FUNCTION imports.can_propose(actor uuid, target imports.jobs) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT target.scope_id IS NOT NULL AND target.requested_by=actor AND
           review.can_use(actor,target.scope_id,target.authority_layer_id,NULL,'ProposeEdit');
$$;

CREATE OR REPLACE FUNCTION review.request_access(target uuid, actor uuid, required_action text DEFAULT NULL) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT FROM review.change_requests r
        LEFT JOIN imports.jobs j ON j.publish_request_id=r.request_id AND j.scope_id IS NOT NULL
        WHERE r.request_id=target AND (
            (j.job_id IS NOT NULL AND review.can_use(actor,r.scope_id,j.authority_layer_id,NULL,
                coalesce(required_action,CASE WHEN r.proposer_id=actor THEN 'ProposeEdit' ELSE 'Review' END)))
            OR (j.job_id IS NULL AND EXISTS (SELECT FROM review.change_items i WHERE i.request_id=r.request_id)
                AND NOT EXISTS (
                    SELECT FROM review.change_items i WHERE i.request_id=r.request_id
                    AND NOT review.can_use(actor,r.scope_id,i.layer_id,i.feature_id,
                        coalesce(required_action,CASE WHEN r.proposer_id=actor THEN 'ProposeEdit' ELSE 'Review' END))
                ))
        )
    );
$$;

CREATE FUNCTION imports.try_shape(wkt text, source_srid integer, declared text)
RETURNS TABLE(shape public.geometry, issue text)
LANGUAGE plpgsql STABLE SET search_path=pg_catalog,pg_temp AS $$
BEGIN
    shape := NULL;
    issue := NULL;
    IF wkt IS NULL THEN issue := 'Source geometry is missing.';
    ELSE
        shape := spatial.checked_shape(public.ST_GeomFromText(wkt,source_srid),declared);
        IF source_srid <> 22992 THEN
            shape := spatial.checked_shape(public.ST_Transform(shape,22992),declared);
        END IF;
    END IF;
    RETURN NEXT;
EXCEPTION WHEN data_exception OR internal_error THEN
    shape := NULL;
    issue := left(SQLERRM,220);
    RETURN NEXT;
END $$;

CREATE FUNCTION imports.try_values(layer text, input jsonb)
RETURNS TABLE(values_json jsonb, issue text)
LANGUAGE plpgsql STABLE AS $$
BEGIN
    values_json := CASE WHEN layer IS NULL THEN input ELSE review.validate_attributes(layer,input) END;
    issue := NULL;
    RETURN NEXT;
EXCEPTION WHEN data_exception OR not_null_violation OR check_violation THEN
    values_json := input;
    issue := left(SQLERRM,220);
    RETURN NEXT;
END $$;

CREATE FUNCTION imports.name_is_safe(value text) RETURNS boolean
LANGUAGE sql IMMUTABLE STRICT AS $$
    SELECT value ~ '^[a-z][a-z0-9_]{0,39}$' AND value NOT IN
        ('objectid','shape','feature_id','layer_id','tableoid','ctid','xmin','cmin','xmax','cmax','oid');
$$;

CREATE FUNCTION imports.row_exists(layer text, scope uuid, key_field text, key_value text, fingerprint bytea)
RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT EXISTS (SELECT FROM imports.published_features m
             WHERE m.layer_id=layer AND m.scope_id=scope AND m.row_fingerprint=fingerprint)
        OR (key_field IS NOT NULL AND key_value IS NOT NULL AND EXISTS (
            SELECT FROM catalog.feature_read p JOIN gis.feature_registry r USING (feature_id)
            JOIN auth.feature_scopes fs USING (feature_id)
            WHERE p.layer_id=layer AND fs.scope_id=scope AND NOT r.archived
              AND lower(btrim(p.attributes->>key_field))=key_value
        ));
$$;

CREATE FUNCTION imports.comparison(target uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
    SELECT jsonb_build_object('jobId',j.job_id,'name',coalesce(j.requested_layer_name,l.label,j.target_layer_id),
        'layerId',coalesce(j.published_layer_id,j.target_layer_id,'imp_'||j.layer_key),'authorityLayerId',j.authority_layer_id,
        'createsLayer',j.requested_layer_name IS NOT NULL,'geometryType',j.geometry_type,'total',j.source_total,
        'accepted',c.accepted,'rejected',c.rejected,'duplicate',c.duplicate,'mapping',j.field_mapping)
    FROM imports.jobs j LEFT JOIN catalog.layers l ON l.layer_id=j.target_layer_id
    CROSS JOIN LATERAL (SELECT count(*) FILTER (WHERE status='ready') AS accepted,
        count(*) FILTER (WHERE status='rejected') AS rejected,count(*) FILTER (WHERE status='duplicate') AS duplicate
        FROM imports.staged_features s WHERE s.job_id=j.job_id) c
    WHERE j.publish_request_id=target AND j.scope_id IS NOT NULL;
$$;

CREATE FUNCTION imports.review_items(target uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
    SELECT jsonb_agg(jsonb_build_object('itemId',md5(s.job_id::text||':'||s.source_row)::uuid,
        'label',coalesce(s.mapped_values->>j.label_field,s.mapped_values->>j.key_field,'Row '||s.source_row),
        'layerId',coalesce(j.published_layer_id,j.target_layer_id,'imp_'||j.layer_key),'featureId',NULL,
        'publishedFeatureId',f.feature_id,'operation','create','srid',22992,'baseVersion',NULL,'currentVersion',NULL,
        'base',NULL,'current',NULL,'stale',false,'changedAttributes',ARRAY(SELECT jsonb_object_keys(s.mapped_values)),
        'geometryChanged',true,'sheetLinksChanged',false,
        'proposed',jsonb_build_object('attributes',s.mapped_values,
            'geometryEwkbHex',encode(public.ST_AsEWKB(s.shape),'hex'),'sheetRowIds','[]'::jsonb,'archived',false)) ORDER BY s.source_row)
    FROM imports.jobs j JOIN LATERAL (
        SELECT * FROM imports.staged_features a WHERE a.job_id=j.job_id AND a.status='ready'
        ORDER BY a.source_row LIMIT 25
    ) s ON true
    LEFT JOIN imports.published_features f ON f.job_id=s.job_id AND f.source_row=s.source_row
    WHERE j.publish_request_id=target AND j.scope_id IS NOT NULL;
$$;

CREATE FUNCTION imports.refresh_read_view() RETURNS void
LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE branches text;
BEGIN
    SELECT string_agg(format(
        'SELECT x.feature_id,x.layer_id,x."OBJECTID",coalesce(nullif(to_jsonb(x)->>%L::text,''''),x."OBJECTID"::text) AS label,
          to_jsonb(x)->>''district_name'' AS district,to_jsonb(x)->>''project_name'' AS project,
          x."Shape"::public.geometry AS shape,to_jsonb(x)-''Shape''-''feature_id''-''layer_id'' AS attributes
         FROM gis.%I x',p.label_field,l.table_name),' UNION ALL ' ORDER BY l.layer_id)
    INTO branches FROM imports.physical_layers p JOIN catalog.layers l USING (layer_id);
    IF branches IS NOT NULL THEN EXECUTE 'CREATE OR REPLACE VIEW catalog.imported_feature_read AS '||branches; END IF;
END $$;

CREATE FUNCTION imports.register_layer(job imports.jobs, reviewer uuid) RETURNS text
LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE
    new_layer text := 'imp_'||job.layer_key;
    new_kind text;
    fields_sql text;
    admins uuid[];
BEGIN
    IF NOT coalesce(imports.name_is_safe(job.layer_key),false) OR length(job.layer_key)>32
        OR job.geometry_type NOT IN ('Point','MultiPoint','MultiLineString','MultiPolygon')
        OR (job.label_field IS NOT NULL AND NOT job.field_mapping ? job.label_field)
        OR EXISTS (SELECT FROM imports.proposed_layer_fields f WHERE f.job_id=job.job_id AND
            (NOT imports.name_is_safe(f.field_name) OR f.data_type NOT IN ('text','integer','number','date'))) THEN
        RAISE EXCEPTION 'Invalid layer registration parameters.' USING ERRCODE='22023';
    END IF;
    PERFORM pg_advisory_xact_lock(22992,701);
    IF EXISTS (SELECT FROM catalog.layers WHERE layer_id=new_layer OR table_name=new_layer) THEN
        RAISE EXCEPTION 'That layer identifier is already registered.' USING ERRCODE='23505';
    END IF;
    SELECT array_agg(DISTINCT g.user_id) INTO admins
    FROM auth.effective_grants g WHERE g.action='ManageUsers' AND NOT EXISTS (
        SELECT FROM catalog.layers l CROSS JOIN auth.scopes s WHERE NOT EXISTS (
            SELECT FROM auth.effective_grants a WHERE a.user_id=g.user_id AND a.action='ManageUsers'
                AND a.layer_id=l.layer_id AND a.scope_id=s.scope_id
        )
    );
    new_kind := CASE job.geometry_type WHEN 'Point' THEN 'Point' WHEN 'MultiPoint' THEN 'MultiPoint'
        WHEN 'MultiLineString' THEN 'MultiLineString' WHEN 'MultiPolygon' THEN 'MultiPolygon' END;
    INSERT INTO catalog.layers(layer_id,workspace_id,table_name,label,geometry_type,srid,style)
    VALUES (new_layer,'basemap',new_layer,job.requested_layer_name,new_kind,22992,
        jsonb_build_object('stroke',job.stroke,'imported',true));

    SELECT string_agg(format(', %I %s',f.field_name,CASE f.data_type
            WHEN 'text' THEN 'text' WHEN 'integer' THEN 'bigint' WHEN 'number' THEN 'double precision' WHEN 'date' THEN 'date' END),
            '' ORDER BY f.ordinal)
      INTO fields_sql FROM imports.proposed_layer_fields f WHERE f.job_id=job.job_id;
    EXECUTE format('CREATE TABLE gis.%I (
        "OBJECTID" integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        layer_id text NOT NULL DEFAULT %L CHECK(layer_id=%L),
        feature_id uuid NOT NULL UNIQUE,
        "Shape" public.geometry(%s,22992) NOT NULL%s,
        FOREIGN KEY (layer_id,"OBJECTID",feature_id) REFERENCES gis.feature_registry(layer_id,object_id,feature_id)
    )',new_layer,new_layer,new_layer,new_kind,coalesce(fields_sql,''));
    EXECUTE format('CREATE TRIGGER feature_identity BEFORE INSERT OR UPDATE ON gis.%I
        FOR EACH ROW EXECUTE FUNCTION gis.assign_feature_identity(%L)',new_layer,new_layer);
    EXECUTE format('CREATE TRIGGER feature_identity_delete AFTER DELETE ON gis.%I
        FOR EACH ROW EXECUTE FUNCTION gis.remove_feature_identity()',new_layer);
    EXECUTE format('CREATE INDEX ON gis.%I USING gist ("Shape")',new_layer);
    INSERT INTO catalog.layer_fields(layer_id,field_name,ordinal,label,field_type,nullable,source_metadata)
        SELECT new_layer,f.field_name,f.ordinal,f.field_name,f.data_type,true,
            jsonb_build_array(f.ordinal,CASE f.data_type
                WHEN 'text' THEN 'esriFieldTypeString' WHEN 'integer' THEN 'esriFieldTypeInteger'
                WHEN 'number' THEN 'esriFieldTypeDouble' WHEN 'date' THEN 'esriFieldTypeDate' END,job.field_mapping->>f.field_name)
        FROM imports.proposed_layer_fields f WHERE f.job_id=job.job_id;
    INSERT INTO imports.physical_layers(layer_id,label_field) VALUES(new_layer,job.label_field);
    PERFORM imports.refresh_read_view();

    INSERT INTO auth.access_grants(user_id,layer_id,scope_id,action,granted_by)
        SELECT a.user_id,new_layer,s.scope_id,'ManageUsers',reviewer
        FROM unnest(admins) a(user_id) CROSS JOIN auth.scopes s
        UNION
        SELECT g.user_id,new_layer,job.scope_id,'View',reviewer FROM auth.effective_grants g
        WHERE job.inherit_readers AND g.layer_id=job.authority_layer_id AND g.scope_id=job.scope_id AND g.action='View'
        UNION SELECT job.requested_by,new_layer,job.scope_id,'View',reviewer
        UNION SELECT reviewer,new_layer,job.scope_id,'View',reviewer
        ON CONFLICT DO NOTHING;
    RETURN new_layer;
END $$;

CREATE FUNCTION imports.publish(target uuid, actor uuid, reason text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE
    request review.change_requests%ROWTYPE;
    job imports.jobs%ROWTYPE;
    row_data imports.staged_features%ROWTYPE;
    layer catalog.layers%ROWTYPE;
    target_layer text;
    columns text;
    new_id uuid;
    attributes jsonb;
BEGIN
    SELECT * INTO request FROM review.change_requests WHERE request_id=target FOR UPDATE;
    SELECT * INTO job FROM imports.jobs WHERE publish_request_id=target AND scope_id IS NOT NULL FOR UPDATE;
    IF NOT FOUND OR request.proposer_id=actor OR NOT review.request_access(target,actor,'Review') OR
        (job.requested_layer_name IS NOT NULL AND NOT review.can_use(actor,job.scope_id,job.authority_layer_id,NULL,'PublishLayer'))
    THEN RAISE EXCEPTION 'Scoped reviewer or layer publication grant required.' USING ERRCODE='42501'; END IF;
    IF request.status='approved' AND request.reviewer_id=actor AND job.status='published' THEN RETURN false; END IF;
    IF request.status<>'submitted' OR job.status<>'submitted' OR NOT job.configured THEN
        RAISE EXCEPTION 'This import is no longer awaiting publication.' USING ERRCODE='23514';
    END IF;
    IF NOT EXISTS(SELECT FROM imports.staged_features s WHERE s.job_id=job.job_id AND s.status='ready') THEN
        RAISE EXCEPTION 'The import has no accepted features.' USING ERRCODE='23514';
    END IF;
    PERFORM set_config('hayyiz.actor_id',actor::text,true);
    target_layer := coalesce(job.target_layer_id,'imp_'||job.layer_key);
    IF job.target_layer_id IS NULL THEN target_layer := imports.register_layer(job,actor); END IF;
    SELECT * INTO STRICT layer FROM catalog.layers l WHERE l.layer_id=target_layer;
    IF EXISTS (SELECT FROM imports.staged_features s WHERE s.job_id=job.job_id AND s.status='ready' AND
        imports.row_exists(target_layer,job.scope_id,job.key_field,s.source_key,s.row_fingerprint)) THEN
        RAISE EXCEPTION 'An accepted feature now duplicates a published feature. Recheck the staging job.' USING ERRCODE='40001';
    END IF;

    FOR row_data IN SELECT s.* FROM imports.staged_features s WHERE s.job_id=job.job_id AND s.status='ready' ORDER BY s.source_row LOOP
        attributes := review.validate_attributes(target_layer,row_data.mapped_values) ||
            coalesce(review.geometry_measures(target_layer,row_data.shape),'{}'::jsonb);
        SELECT string_agg(format('%I',key),',' ORDER BY key) INTO columns FROM jsonb_object_keys(attributes) k(key);
        IF columns IS NULL THEN
            EXECUTE format('INSERT INTO gis.%I ("Shape") VALUES ($1) RETURNING feature_id',layer.table_name)
                INTO new_id USING row_data.shape;
        ELSE
            EXECUTE format('INSERT INTO gis.%1$I ("Shape",%2$s)
                SELECT $1,%2$s FROM jsonb_populate_record(NULL::gis.%1$I,$2) RETURNING feature_id',layer.table_name,columns)
                INTO new_id USING row_data.shape,attributes;
        END IF;
        INSERT INTO auth.feature_scopes(feature_id,scope_id) VALUES(new_id,job.scope_id);
        INSERT INTO imports.published_features(job_id,source_row,feature_id,layer_id,scope_id,row_fingerprint)
        VALUES(job.job_id,row_data.source_row,new_id,target_layer,job.scope_id,row_data.row_fingerprint);
    END LOOP;
    UPDATE imports.jobs SET status='published',published_layer_id=target_layer,updated_at=clock_timestamp() WHERE job_id=job.job_id;
    UPDATE review.change_requests SET status='approved',reviewer_id=actor,decided_at=clock_timestamp(),decision_reason=reason
        WHERE request_id=target;
    RETURN true;
END $$;

CREATE FUNCTION imports.on_review_decision() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
BEGIN
    UPDATE imports.jobs SET status='rejected',updated_at=clock_timestamp()
        WHERE publish_request_id=NEW.request_id AND status='submitted' AND scope_id IS NOT NULL;
    RETURN NULL;
END $$;
CREATE TRIGGER reject_import AFTER UPDATE OF status ON review.change_requests
    FOR EACH ROW WHEN (NEW.status='rejected' AND OLD.status='submitted') EXECUTE FUNCTION imports.on_review_decision();

REVOKE ALL ON FUNCTION imports.publish(uuid,uuid,text),imports.register_layer(imports.jobs,uuid),
    imports.refresh_read_view(),imports.on_review_decision() FROM PUBLIC;
DO $$ BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_import_publisher') THEN
        CREATE ROLE hayyiz_import_publisher NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE;
    END IF;
END $$;
GRANT USAGE ON SCHEMA auth,catalog,gis,review,spatial,imports,audit,ref TO hayyiz_import_publisher;
GRANT CREATE ON SCHEMA gis,catalog,imports TO hayyiz_import_publisher;
GRANT SELECT ON catalog.layers,catalog.layer_fields,catalog.feature_read,auth.effective_grants,auth.scopes,
    auth.feature_scopes,gis.feature_registry,imports.jobs,imports.staged_features,imports.proposed_layer_fields,
    imports.physical_layers,imports.published_features,review.change_requests,review.change_items,
    ref.primary_use,ref.secondary_use TO hayyiz_import_publisher;
GRANT SELECT,INSERT ON gis.cp_parcel,gis.au_cluster,gis.au_setback_area,gis.au_gross_land_area,gis.au_district_project
    TO hayyiz_import_publisher;
GRANT INSERT ON catalog.layers,catalog.layer_fields,imports.physical_layers,gis.feature_registry,
    auth.access_grants,auth.feature_scopes,imports.published_features,audit.events TO hayyiz_import_publisher;
GRANT REFERENCES ON gis.feature_registry TO hayyiz_import_publisher;
GRANT UPDATE (status,published_layer_id,updated_at) ON imports.jobs TO hayyiz_import_publisher;
GRANT UPDATE (status,reviewer_id,decided_at,decision_reason) ON review.change_requests TO hayyiz_import_publisher;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA gis,audit TO hayyiz_import_publisher;
GRANT EXECUTE ON FUNCTION imports.register_layer(imports.jobs,uuid),imports.refresh_read_view() TO hayyiz_import_publisher;
ALTER VIEW catalog.imported_feature_read OWNER TO hayyiz_import_publisher;
ALTER FUNCTION imports.publish(uuid,uuid,text) OWNER TO hayyiz_import_publisher;
ALTER FUNCTION imports.on_review_decision() OWNER TO hayyiz_import_publisher;
REVOKE CREATE ON SCHEMA imports FROM hayyiz_import_publisher;
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT USAGE ON SCHEMA imports TO hayyiz_api;
        GRANT SELECT ON catalog.feature_read,imports.jobs,imports.staged_features,imports.proposed_layer_fields,
            imports.published_features TO hayyiz_api;
        GRANT INSERT ON imports.jobs,imports.staged_features,imports.proposed_layer_fields TO hayyiz_api;
        GRANT DELETE ON imports.staged_features,imports.proposed_layer_fields TO hayyiz_api;
        GRANT UPDATE (status,source_crs,source_encoding,geometry_type,source_total,dropped_dimensions,preview_revision,
            configured,error_details,source_fields,field_mapping,key_field,label_field,publish_request_id,updated_at)
            ON imports.jobs TO hayyiz_api;
        GRANT UPDATE (mapped_values,shape,status,errors,source_key,row_fingerprint) ON imports.staged_features TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION imports.publish(uuid,uuid,text) TO hayyiz_api;
    END IF;
END $$;
