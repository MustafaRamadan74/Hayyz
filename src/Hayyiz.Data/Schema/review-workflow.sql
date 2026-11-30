ALTER TABLE review.change_requests
    ADD COLUMN revision integer NOT NULL DEFAULT 1 CHECK (revision > 0),
    ADD COLUMN submitted_at timestamptz,
    ADD COLUMN supersedes_request_id uuid REFERENCES review.change_requests;
CREATE INDEX ON review.change_requests (supersedes_request_id) WHERE supersedes_request_id IS NOT NULL;

ALTER TABLE review.change_items ADD COLUMN proposed_sheet_row_ids uuid[];
ALTER TABLE review.base_versions ADD COLUMN sheet_row_ids uuid[];

CREATE TABLE review.published_creations (
    item_id uuid PRIMARY KEY REFERENCES review.change_items,
    feature_id uuid NOT NULL UNIQUE REFERENCES gis.feature_registry
);

CREATE FUNCTION review.can_use(actor uuid, scope uuid, layer text, feature uuid, required_action text) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT FROM auth.effective_grants g
        WHERE g.user_id=actor AND g.scope_id=scope AND g.layer_id=layer AND g.action='View'
    ) AND EXISTS (
        SELECT FROM auth.effective_grants g
        WHERE g.user_id=actor AND g.scope_id=scope AND g.layer_id=layer AND g.action=required_action
    ) AND (feature IS NULL OR EXISTS (
        SELECT FROM auth.feature_scopes f JOIN gis.feature_registry r USING (feature_id)
        WHERE f.feature_id=feature AND f.scope_id=scope AND r.layer_id=layer
    ));
$$;

CREATE FUNCTION review.request_access(target uuid, actor uuid, required_action text DEFAULT NULL) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT FROM review.change_requests r
        WHERE r.request_id=target
          AND EXISTS (SELECT FROM review.change_items i WHERE i.request_id=r.request_id)
          AND NOT EXISTS (
              SELECT FROM review.change_items i WHERE i.request_id=r.request_id
              AND NOT review.can_use(actor,r.scope_id,i.layer_id,i.feature_id,
                  coalesce(required_action,CASE WHEN r.proposer_id=actor THEN 'ProposeEdit' ELSE 'Review' END))
          )
    );
$$;

CREATE FUNCTION review.feature_sheet_ids(feature uuid) RETURNS uuid[]
LANGUAGE sql STABLE AS $$
    SELECT ARRAY(SELECT sheet_row_id FROM records.feature_sheet_rows
                 WHERE feature_id=feature ORDER BY sheet_row_id);
$$;

CREATE FUNCTION review.sort_sheet_ids(row_ids uuid[]) RETURNS uuid[]
LANGUAGE sql IMMUTABLE STRICT AS $$
    SELECT ARRAY(SELECT row_id FROM unnest(row_ids) AS selected(row_id) ORDER BY row_id);
$$;

CREATE FUNCTION review.can_link_sheets(layer text, scope uuid, row_ids uuid[]) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT NOT EXISTS (
        SELECT FROM unnest(row_ids) AS selected(row_id)
        WHERE NOT EXISTS (SELECT FROM records.sheet_rows s WHERE s.sheet_row_id=selected.row_id AND s.layer_id=layer)
           OR (
               EXISTS (SELECT FROM records.feature_sheet_rows f WHERE f.sheet_row_id=selected.row_id)
               AND NOT EXISTS (
                   SELECT FROM records.feature_sheet_rows f JOIN auth.feature_scopes s USING (feature_id)
                   WHERE f.sheet_row_id=selected.row_id AND s.scope_id=scope
               )
           )
    );
$$;

CREATE FUNCTION review.validate_attributes(layer text, attrs jsonb) RETURNS jsonb
LANGUAGE plpgsql STABLE AS $$
DECLARE
    table_name text;
    typed jsonb;
BEGIN
    SELECT l.table_name INTO STRICT table_name FROM catalog.layers l WHERE l.layer_id=layer;
    IF jsonb_typeof(attrs) IS DISTINCT FROM 'object' OR EXISTS (
        SELECT FROM jsonb_each(attrs) AS a(key,value)
        LEFT JOIN catalog.layer_fields field ON field.layer_id=layer AND field.field_name=a.key
        WHERE field.field_name IS NULL
           OR a.key IN ('OBJECTID','Shape','geom_Area','geom_Length','Shape_Area','Shape_Length')
           OR (a.value='null'::jsonb AND NOT field.nullable)
           OR (a.value<>'null'::jsonb AND jsonb_typeof(a.value) IS DISTINCT FROM CASE
                WHEN field.source_metadata->>1 IN ('esriFieldTypeString','esriFieldTypeDate') THEN 'string'
                WHEN field.source_metadata->>1 IN ('esriFieldTypeInteger','esriFieldTypeSmallInteger','esriFieldTypeSingle',
                                          'esriFieldTypeDouble') THEN 'number'
                ELSE NULL END)
    ) THEN
        RAISE EXCEPTION 'Invalid or read-only feature attributes' USING ERRCODE='22023';
    END IF;
    EXECUTE format('SELECT to_jsonb(jsonb_populate_record(NULL::gis.%I,$1))',table_name) INTO typed USING attrs;
    IF EXISTS (
        SELECT FROM jsonb_each(typed) a JOIN catalog.layer_fields f ON f.layer_id=layer AND f.field_name=a.key
        WHERE attrs ? a.key AND a.value<>'null'::jsonb AND CASE f.domain_name
            WHEN 'primary_use' THEN NOT EXISTS (SELECT FROM ref.primary_use d WHERE d.code=a.value::integer)
            WHEN 'secondary_use' THEN NOT EXISTS (SELECT FROM ref.secondary_use d WHERE d.code=a.value::integer)
            ELSE false END
    ) THEN
        RAISE EXCEPTION 'Attribute value is outside its coded domain' USING ERRCODE='22023';
    END IF;
    RETURN coalesce((SELECT jsonb_object_agg(key,typed->key) FROM jsonb_object_keys(attrs) AS input(key)), '{}'::jsonb);
END $$;

CREATE FUNCTION review.validate_shape(wkt text) RETURNS public.geometry
LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE
    shape public.geometry;
BEGIN
    BEGIN
        shape := public.ST_GeomFromText(wkt,22992);
    EXCEPTION WHEN OTHERS THEN
        RAISE EXCEPTION 'Malformed polygon WKT' USING ERRCODE='22023';
    END;
    IF public.GeometryType(shape) NOT IN ('POLYGON','MULTIPOLYGON') OR public.ST_NDims(shape)<>2
       OR public.ST_IsEmpty(shape) OR NOT public.ST_IsValid(shape) OR public.ST_Area(shape)<=0
       OR public.ST_Area(shape)='Infinity'::double precision OR public.ST_Area(shape)='NaN'::double precision THEN
        RAISE EXCEPTION 'Supply a valid two-dimensional polygon in EPSG:22992' USING ERRCODE='22023';
    END IF;
    RETURN public.ST_Multi(shape);
END $$;

CREATE FUNCTION review.geometry_measures(layer text, shape public.geometry) RETURNS jsonb
LANGUAGE sql STABLE STRICT AS $$
    SELECT coalesce(jsonb_object_agg(field_name,CASE WHEN field_name IN ('geom_Area','Shape_Area')
                        THEN public.ST_Area(shape) ELSE public.ST_Perimeter(shape) END),'{}'::jsonb)
    FROM catalog.layer_fields f WHERE f.layer_id=layer
      AND f.field_name IN ('geom_Area','geom_Length','Shape_Area','Shape_Length');
$$;

CREATE FUNCTION review.item_comparison(target uuid) RETURNS jsonb
LANGUAGE sql STABLE AS $$
    WITH versions AS (
        SELECT i.*, c.feature_id AS published_feature_id, f.version AS current_version,
               f.archived AS current_archived, p.attributes AS current_attrs, p.shape AS current_shape,
               review.feature_sheet_ids(i.feature_id) AS current_sheets,
               CASE WHEN i.feature_id IS NULL THEN NULL WHEN b.item_id IS NULL THEN p.attributes
                    ELSE b.values_snapshot-'feature_id'-'layer_id' END AS base_attrs,
               CASE WHEN i.feature_id IS NULL THEN NULL WHEN b.item_id IS NULL THEN p.shape ELSE b.shape_snapshot END AS base_shape,
               coalesce(b.sheet_row_ids,review.feature_sheet_ids(i.feature_id)) AS base_sheets
        FROM review.change_items i
        LEFT JOIN review.base_versions b USING (item_id)
        LEFT JOIN review.published_creations c USING (item_id)
        LEFT JOIN gis.feature_registry f ON f.feature_id=coalesce(i.feature_id,c.feature_id)
        LEFT JOIN catalog.feature_read p ON p.feature_id=f.feature_id
        WHERE i.request_id=target
    ), compared AS (
        SELECT versions.*, coalesce(base_attrs,'{}'::jsonb)||proposed_values||
                    coalesce(review.geometry_measures(layer_id,proposed_shape),'{}'::jsonb) AS final_attrs,
               coalesce(proposed_shape,base_shape) AS final_shape, coalesce(proposed_sheet_row_ids,base_sheets) AS final_sheets
        FROM versions
    )
    SELECT coalesce(jsonb_agg(jsonb_build_object(
        'itemId',item_id,'layerId',layer_id,'featureId',feature_id,'publishedFeatureId',published_feature_id,
        'operation',operation,'srid',22992,'baseVersion',base_version,'currentVersion',current_version,
        'stale',feature_id IS NOT NULL AND
            (current_version IS DISTINCT FROM base_version OR current_archived OR base_sheets<>current_sheets),
        'base',CASE WHEN feature_id IS NOT NULL THEN jsonb_build_object(
            'attributes',base_attrs,'geometryEwkbHex',encode(ST_AsEWKB(base_shape),'hex'),'sheetRowIds',base_sheets) END,
        'proposed',jsonb_build_object('attributes',final_attrs,'geometryEwkbHex',encode(ST_AsEWKB(final_shape),'hex'),
                                     'sheetRowIds',final_sheets,'archived',operation='archive'),
        'current',CASE WHEN current_version IS NOT NULL THEN jsonb_build_object(
            'attributes',current_attrs,'geometryEwkbHex',encode(ST_AsEWKB(current_shape),'hex'),
            'sheetRowIds',current_sheets,'archived',current_archived) END,
        'changedAttributes',ARRAY(
            SELECT key FROM jsonb_object_keys(final_attrs) AS attr(key)
            WHERE base_attrs->key IS DISTINCT FROM final_attrs->key ORDER BY key
        ),
        'geometryChanged',ST_AsEWKB(base_shape) IS DISTINCT FROM ST_AsEWKB(final_shape),
        'sheetLinksChanged',base_sheets<>final_sheets
    ) ORDER BY layer_id,feature_id,item_id),'[]'::jsonb)
    FROM compared;
$$;

CREATE FUNCTION review.apply_feature_changes(target uuid, actor uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE
    item record;
    values_to_write jsonb;
    columns text;
    assignments text;
    target_feature uuid;
    username text;
BEGIN
    IF review.lock_publication(target,actor)<>'ready' THEN RETURN; END IF;
    IF NOT review.request_access(target,actor,'Review') THEN
        RAISE EXCEPTION 'Missing scoped review permission' USING ERRCODE='42501';
    END IF;
    IF EXISTS (
        SELECT FROM review.change_items i
        JOIN review.change_requests r USING (request_id)
        LEFT JOIN review.base_versions b USING (item_id)
        WHERE i.request_id=target AND (
            (b.sheet_row_ids IS NOT NULL AND b.sheet_row_ids<>review.feature_sheet_ids(i.feature_id))
            OR NOT review.can_link_sheets(i.layer_id,r.scope_id,i.proposed_sheet_row_ids)
        )
    ) THEN
        RAISE EXCEPTION 'Sheet links changed after submission' USING ERRCODE='40001';
    END IF;
    SELECT "UserName" INTO STRICT username FROM auth.users WHERE "Id"=actor;

    FOR item IN
        SELECT i.*, l.table_name, r.scope_id FROM review.change_items i
        JOIN catalog.layers l USING (layer_id) JOIN review.change_requests r USING (request_id)
        WHERE i.request_id=target ORDER BY i.feature_id NULLS LAST,i.item_id
    LOOP
        IF item.operation='archive' THEN CONTINUE; END IF;
        IF item.operation NOT IN ('create','update') THEN
            RAISE EXCEPTION 'Unsupported publication operation' USING ERRCODE='22023';
        END IF;

        target_feature := item.feature_id;
        values_to_write := review.validate_attributes(item.layer_id,item.proposed_values)
                           || coalesce(review.geometry_measures(item.layer_id,item.proposed_shape),'{}'::jsonb);
        SELECT string_agg(format('%I',key),', ' ORDER BY key),
               string_agg(format('%1$I=patch.%1$I',key),', ' ORDER BY key)
        INTO columns,assignments FROM jsonb_object_keys(values_to_write) AS patch(key);

        IF item.operation='create' THEN
            IF item.proposed_shape IS NULL THEN
                RAISE EXCEPTION 'A new feature needs geometry' USING ERRCODE='22023';
            END IF;
            IF columns IS NULL THEN
                EXECUTE format('INSERT INTO gis.%I ("Shape") VALUES ($1) RETURNING feature_id',item.table_name)
                INTO target_feature USING item.proposed_shape;
            ELSE
                EXECUTE format('INSERT INTO gis.%1$I ("Shape", %2$s)
                    SELECT $1, %2$s FROM jsonb_populate_record(NULL::gis.%1$I,$2) RETURNING feature_id',
                    item.table_name,columns)
                INTO target_feature USING item.proposed_shape,values_to_write;
            END IF;
            INSERT INTO auth.feature_scopes (feature_id,scope_id) VALUES (target_feature,item.scope_id);
            INSERT INTO review.published_creations (item_id,feature_id) VALUES (item.item_id,target_feature);
        ELSIF columns IS NOT NULL OR item.proposed_shape IS NOT NULL THEN
            EXECUTE format('UPDATE gis.%1$I f SET %2$s
                FROM jsonb_populate_record(NULL::gis.%1$I,$1) patch WHERE f.feature_id=$3',
                item.table_name,concat_ws(', ',assignments,
                    CASE WHEN item.proposed_shape IS NOT NULL THEN '"Shape"=$2' END))
            USING values_to_write,item.proposed_shape,target_feature;
        END IF;

        IF item.proposed_sheet_row_ids IS NOT NULL THEN
            DELETE FROM records.feature_sheet_rows f WHERE f.feature_id=target_feature
                AND NOT (f.sheet_row_id=ANY(item.proposed_sheet_row_ids));
            INSERT INTO records.feature_sheet_rows (sheet_row_id,layer_id,feature_id,confirmed_by,confirmed_by_user_id)
                SELECT row_id,item.layer_id,target_feature,coalesce(username,actor::text),actor
                FROM unnest(item.proposed_sheet_row_ids) AS selected(row_id)
                ON CONFLICT (sheet_row_id,feature_id) DO NOTHING;
        END IF;
    END LOOP;
END $$;

REVOKE ALL ON FUNCTION review.apply_feature_changes(uuid,uuid) FROM PUBLIC;

DO $$
BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT USAGE ON SCHEMA review TO hayyiz_api;
        GRANT SELECT,INSERT ON review.change_requests TO hayyiz_api;
        GRANT UPDATE (status,revision,submitted_at,reviewer_id,decided_at,decision_reason)
            ON review.change_requests TO hayyiz_api;
        GRANT SELECT,INSERT,DELETE ON review.change_items TO hayyiz_api;
        GRANT SELECT,INSERT,DELETE ON review.base_versions TO hayyiz_api;
        GRANT SELECT ON review.published_creations TO hayyiz_api;
        GRANT UPDATE (version,archived) ON gis.feature_registry TO hayyiz_api;
        GRANT EXECUTE ON FUNCTION review.apply_feature_changes(uuid,uuid) TO hayyiz_api;
    END IF;
END $$;
