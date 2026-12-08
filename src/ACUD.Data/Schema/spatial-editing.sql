CREATE SCHEMA spatial;

ALTER TABLE review.change_items ALTER COLUMN proposed_shape TYPE public.geometry(Geometry,22992);
ALTER TABLE review.base_versions ALTER COLUMN shape_snapshot TYPE public.geometry(Geometry,22992);

CREATE FUNCTION spatial.family(kind text) RETURNS text
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
    SELECT CASE upper(kind)
        WHEN 'POINT' THEN 'point' WHEN 'MULTIPOINT' THEN 'point'
        WHEN 'LINESTRING' THEN 'line' WHEN 'MULTILINESTRING' THEN 'line'
        WHEN 'POLYGON' THEN 'polygon' WHEN 'MULTIPOLYGON' THEN 'polygon' END;
$$;

CREATE FUNCTION spatial.checked_shape(shape public.geometry, declared text) RETURNS public.geometry
LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE
    actual text := public.GeometryType(shape);
    wanted text := upper(declared);
BEGIN
    IF spatial.family(actual) IS DISTINCT FROM spatial.family(wanted)
       OR spatial.family(wanted) IS NULL OR public.ST_NDims(shape)<>2 OR public.ST_IsEmpty(shape) THEN
        RAISE EXCEPTION 'Supply a non-empty, two-dimensional % geometry.', declared USING ERRCODE='22023';
    END IF;
    IF public.ST_NPoints(shape)>20000 OR EXISTS (
        SELECT FROM public.ST_DumpPoints(shape) p
        WHERE NOT (public.ST_X(p.geom) BETWEEN -1e12 AND 1e12
                   AND public.ST_Y(p.geom) BETWEEN -1e12 AND 1e12)
    ) THEN
        RAISE EXCEPTION 'Geometry exceeds the coordinate or vertex limit.' USING ERRCODE='22023';
    END IF;
    IF NOT public.ST_IsValid(shape) THEN
        RAISE EXCEPTION '%', public.ST_IsValidReason(shape) USING ERRCODE='22023';
    END IF;
    IF actual=wanted THEN RETURN shape; END IF;
    IF wanted LIKE 'MULTI%' THEN RETURN public.ST_Multi(shape); END IF;
    IF public.ST_NumGeometries(shape)=1 THEN RETURN public.ST_GeometryN(shape,1); END IF;
    RAISE EXCEPTION 'The selected layer requires a single % geometry.', declared USING ERRCODE='22023';
END $$;

CREATE FUNCTION spatial.parse_shape(wkt text, srid integer, declared text) RETURNS public.geometry
LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE shape public.geometry;
BEGIN
    BEGIN
        shape := public.ST_GeomFromText(wkt,srid);
    EXCEPTION WHEN data_exception OR internal_error THEN
        RAISE EXCEPTION 'Malformed geometry WKT.' USING ERRCODE='22023';
    END;
    RETURN spatial.checked_shape(shape,declared);
END $$;

CREATE FUNCTION review.validate_layer_shape(layer text, wkt text) RETURNS public.geometry
LANGUAGE sql STABLE STRICT AS $$
    SELECT spatial.parse_shape(wkt,l.srid,l.geometry_type) FROM catalog.layers l WHERE l.layer_id=layer;
$$;

CREATE OR REPLACE FUNCTION review.geometry_measures(layer text, shape public.geometry) RETURNS jsonb
LANGUAGE sql STABLE STRICT AS $$
    SELECT coalesce(jsonb_object_agg(field_name,CASE
        WHEN field_name IN ('geom_Area','Shape_Area') THEN public.ST_Area(shape)
        WHEN spatial.family(public.GeometryType(shape))='polygon' THEN public.ST_Perimeter(shape)
        ELSE public.ST_Length(shape) END),'{}'::jsonb)
    FROM catalog.layer_fields f WHERE f.layer_id=layer
    AND f.field_name IN ('geom_Area','geom_Length','Shape_Area','Shape_Length');
$$;

CREATE FUNCTION spatial.point_json(p public.geometry) RETURNS jsonb
LANGUAGE sql IMMUTABLE STRICT AS $$
    SELECT jsonb_build_object('x',public.ST_X(p),'y',public.ST_Y(p));
$$;

CREATE FUNCTION spatial.snap_geometry(reference public.geometry, input public.geometry, mode text, tolerance double precision)
RETURNS jsonb LANGUAGE sql IMMUTABLE STRICT AS $$
    WITH nearest AS (
        SELECT CASE WHEN mode='vertex' OR spatial.family(public.GeometryType(reference))='point' THEN (
            SELECT p.geom FROM public.ST_DumpPoints(reference) p
            ORDER BY public.ST_Distance(input,p.geom),p.path LIMIT 1
        ) ELSE public.ST_ClosestPoint(CASE WHEN spatial.family(public.GeometryType(reference))='polygon'
                                           THEN public.ST_Boundary(reference) ELSE reference END,input) END AS point
    ), measured AS (
        SELECT point,public.ST_Distance(input,point) AS distance FROM nearest
    )
    SELECT jsonb_build_object('source',spatial.point_json(input),'target',
            CASE WHEN distance<=tolerance THEN spatial.point_json(point) END,
            'distanceMetres',distance,'toleranceMetres',tolerance,'mode',mode)
    FROM measured;
$$;

CREATE FUNCTION spatial.replace_polygon_ring(shape public.geometry, part integer, ring integer, replacement public.geometry)
RETURNS public.geometry LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE
    polygon public.geometry := public.ST_GeometryN(shape,part+1);
    changed public.geometry;
BEGIN
    IF polygon IS NULL OR ring>public.ST_NumInteriorRings(polygon) THEN
        RAISE EXCEPTION 'The selected polygon part or ring is unavailable.' USING ERRCODE='22023';
    END IF;
    changed := public.ST_MakePolygon(
        CASE WHEN ring=0 THEN replacement ELSE public.ST_ExteriorRing(polygon) END,
        ARRAY(SELECT CASE WHEN h=ring THEN replacement ELSE public.ST_InteriorRingN(polygon,h) END
              FROM generate_series(1,public.ST_NumInteriorRings(polygon)) AS holes(h))
    );
    RETURN (
        SELECT public.ST_Multi(public.ST_Collect(
            CASE WHEN d.path[1]=part+1 THEN changed ELSE d.geom END ORDER BY d.path
        )) FROM public.ST_Dump(public.ST_Multi(shape)) d
    );
END $$;

CREATE FUNCTION spatial.edit_vertex(shape public.geometry, edit jsonb) RETURNS public.geometry
LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE
    part integer := coalesce((edit->>'part')::integer,0);
    ring integer := coalesce((edit->>'ring')::integer,0);
    index integer := (edit->>'index')::integer;
    action text := edit->>'action';
    polygon public.geometry := public.ST_GeometryN(shape,part+1);
    ring_path public.geometry;
    point public.geometry;
    points public.geometry[];
    line public.geometry;
BEGIN
    ring_path := CASE WHEN ring=0 THEN public.ST_ExteriorRing(polygon) ELSE public.ST_InteriorRingN(polygon,ring) END;
    IF ring_path IS NULL OR index<0 OR index>=public.ST_NPoints(ring_path)-1 THEN
        RAISE EXCEPTION 'The selected polygon vertex is unavailable.' USING ERRCODE='22023';
    END IF;
    IF action<>'remove' THEN
        point := public.ST_SetSRID(public.ST_MakePoint((edit->>'x')::double precision,(edit->>'y')::double precision),
                                   public.ST_SRID(shape));
    END IF;
    SELECT ARRAY(
        SELECT p FROM (
            SELECT (d.path[1]-1)*2 AS ordinal,
                   CASE WHEN d.path[1]-1=index AND action='move' THEN point ELSE d.geom END AS p
            FROM public.ST_DumpPoints(ring_path) d
            WHERE d.path[1]<public.ST_NPoints(ring_path) AND NOT (d.path[1]-1=index AND action='remove')
            UNION ALL SELECT index*2+1,point WHERE action='add'
        ) vertices ORDER BY ordinal
    ) INTO points;
    IF cardinality(points)<3 THEN
        RAISE EXCEPTION 'A polygon ring needs at least three vertices.' USING ERRCODE='22023';
    END IF;
    line := public.ST_MakeLine(array_append(points,points[1]));
    RETURN spatial.replace_polygon_ring(shape,part,ring,line);
END $$;

CREATE FUNCTION spatial.ring_arc(path public.geometry, start_fraction double precision, end_fraction double precision)
RETURNS public.geometry LANGUAGE sql IMMUTABLE STRICT AS $$
    SELECT CASE WHEN start_fraction<end_fraction THEN public.ST_LineSubstring(path,start_fraction,end_fraction)
        ELSE public.ST_MakeLine(public.ST_LineSubstring(path,start_fraction,1),public.ST_LineSubstring(path,0,end_fraction))
    END;
$$;

CREATE FUNCTION spatial.reshape(shape public.geometry, sketch public.geometry, part integer, direction text, tolerance double precision)
RETURNS TABLE(proposed public.geometry, snaps jsonb) LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE
    boundary public.geometry := public.ST_ExteriorRing(public.ST_GeometryN(shape,part+1));
    from_point public.geometry := public.ST_StartPoint(sketch);
    to_point public.geometry := public.ST_EndPoint(sketch);
    a double precision;
    b double precision;
    snapped_from public.geometry;
    snapped_to public.geometry;
    retained public.geometry;
BEGIN
    IF boundary IS NULL OR NOT public.ST_IsSimple(sketch)
       OR NOT public.ST_DWithin(boundary,from_point,tolerance)
       OR NOT public.ST_DWithin(boundary,to_point,tolerance) THEN
        RAISE EXCEPTION 'Reshape needs a simple line with both endpoints within tolerance of the selected exterior ring.'
            USING ERRCODE='22023';
    END IF;
    a := public.ST_LineLocatePoint(boundary,from_point);
    b := public.ST_LineLocatePoint(boundary,to_point);
    snapped_from := public.ST_LineInterpolatePoint(boundary,a);
    snapped_to := public.ST_LineInterpolatePoint(boundary,b);
    IF public.ST_Equals(snapped_from,snapped_to) THEN
        RAISE EXCEPTION 'Reshape endpoints must anchor at different positions.' USING ERRCODE='22023';
    END IF;
    sketch := public.ST_SetPoint(public.ST_SetPoint(sketch,0,snapped_from),public.ST_NPoints(sketch)-1,snapped_to);
    IF direction='forward' THEN
        retained := spatial.ring_arc(boundary,b,a);
    ELSE
        sketch := public.ST_Reverse(sketch);
        retained := spatial.ring_arc(boundary,a,b);
    END IF;
    proposed := spatial.replace_polygon_ring(shape,part,0,public.ST_MakeLine(sketch,retained));
    snaps := jsonb_build_array(
        jsonb_build_object('source',spatial.point_json(from_point),'target',spatial.point_json(snapped_from),
            'distanceMetres',public.ST_Distance(from_point,snapped_from),'toleranceMetres',tolerance,'mode','edge'),
        jsonb_build_object('source',spatial.point_json(to_point),'target',spatial.point_json(snapped_to),
            'distanceMetres',public.ST_Distance(to_point,snapped_to),'toleranceMetres',tolerance,'mode','edge'));
    RETURN NEXT;
END $$;

CREATE FUNCTION spatial.connected_union(shapes public.geometry[]) RETURNS public.geometry
LANGUAGE plpgsql IMMUTABLE STRICT AS $$
DECLARE connected integer;
BEGIN
    WITH RECURSIVE pairs AS (
        SELECT a.n AS left_id,b.n AS right_id
        FROM unnest(shapes) WITH ORDINALITY a(g,n)
        JOIN unnest(shapes) WITH ORDINALITY b(g,n) ON a.n<>b.n
        WHERE a.g && b.g AND public.ST_Touches(a.g,b.g)
          AND public.ST_Length(public.ST_Intersection(public.ST_Boundary(a.g),public.ST_Boundary(b.g)))>0
    ), visited(n) AS (
        SELECT 1::bigint UNION SELECT pairs.right_id FROM visited JOIN pairs ON pairs.left_id=visited.n
    )
    SELECT count(*) INTO connected FROM visited;
    IF connected<>cardinality(shapes) THEN
        RAISE EXCEPTION 'Merge requires a connected group with shared edges.' USING ERRCODE='22023';
    END IF;
    IF EXISTS (
        SELECT FROM unnest(shapes) WITH ORDINALITY a(g,n)
        JOIN unnest(shapes) WITH ORDINALITY b(g,n) ON a.n<b.n
        WHERE a.g && b.g AND public.ST_Area(public.ST_Intersection(a.g,b.g))>1e-6
    ) THEN
        RAISE EXCEPTION 'Merge inputs overlap in their interiors.' USING ERRCODE='22023';
    END IF;
    RETURN public.ST_UnaryUnion(public.ST_Collect(shapes));
END $$;

CREATE FUNCTION spatial.propose(operation text, family_type text, srid integer, source_wkts text[], command jsonb)
RETURNS TABLE(result_no integer, shape public.geometry, snaps jsonb)
LANGUAGE plpgsql STABLE AS $$
DECLARE
    sources public.geometry[] := ARRAY(
        SELECT spatial.parse_shape(wkt,srid,family_type) FROM unnest(source_wkts) WITH ORDINALITY AS s(wkt,ordinal)
        ORDER BY ordinal);
    original public.geometry := sources[1];
    parts public.geometry[];
    proposed public.geometry;
    line public.geometry;
    area double precision;
BEGIN
    snaps := '[]'::jsonb;
    IF operation NOT IN ('draw','replace','attributes') AND array_position(sources,NULL) IS NOT NULL THEN
        RAISE EXCEPTION 'The source feature needs an approved geometry for this operation.' USING ERRCODE='22023';
    END IF;
    CASE operation
        WHEN 'draw','replace','multipart','holes' THEN
            proposed := spatial.parse_shape(command->>'geometryWkt',srid,family_type);
        WHEN 'attributes' THEN proposed := original;
        WHEN 'move' THEN
            proposed := public.ST_Translate(original,(command->>'deltaX')::double precision,(command->>'deltaY')::double precision);
        WHEN 'rotate' THEN
            proposed := public.ST_Rotate(original,radians((command->>'angleDegrees')::double precision),
                                  (command->>'pivotX')::double precision,(command->>'pivotY')::double precision);
        WHEN 'vertices' THEN proposed := spatial.edit_vertex(original,command->'vertex');
        WHEN 'reshape' THEN
            line := spatial.parse_shape(command->>'toolWkt',srid,'LineString');
            SELECT r.proposed,r.snaps INTO proposed,snaps
            FROM spatial.reshape(original,line,coalesce((command->>'part')::integer,0),command->>'pathToReplace',
                coalesce((command->>'toleranceMetres')::double precision,0.001)) r;
        WHEN 'split' THEN
            line := spatial.parse_shape(command->>'toolWkt',srid,'LineString');
            IF NOT public.ST_IsSimple(line) THEN
                RAISE EXCEPTION 'Split needs a simple cut line.' USING ERRCODE='22023';
            END IF;
            SELECT ARRAY(
                SELECT d.geom FROM public.ST_Dump(public.ST_Split(original,line)) d
                WHERE public.GeometryType(d.geom)='POLYGON'
                ORDER BY public.ST_XMin(d.geom),public.ST_YMin(d.geom),public.ST_AsEWKB(d.geom)
            ) INTO parts;
            IF cardinality(parts)<=public.ST_NumGeometries(original) OR cardinality(parts)>49 THEN
                RAISE EXCEPTION 'Split must actually cut a polygon and produce at most 49 parts.' USING ERRCODE='22023';
            END IF;
            SELECT sum(public.ST_Area(p)) INTO area FROM unnest(parts) AS part(p);
            IF abs(area-public.ST_Area(original))>greatest(1e-6,public.ST_Area(original)*1e-9) THEN
                RAISE EXCEPTION 'Split failed the area conservation check.' USING ERRCODE='22023';
            END IF;
        WHEN 'merge' THEN proposed := spatial.connected_union(sources);
        ELSE RAISE EXCEPTION 'Unsupported spatial operation.' USING ERRCODE='22023';
    END CASE;
    FOREACH proposed IN ARRAY coalesce(parts,ARRAY[proposed])
    LOOP
        result_no := coalesce(result_no,0)+1;
        shape := spatial.checked_shape(proposed,family_type);
        RETURN NEXT;
    END LOOP;
END $$;

CREATE FUNCTION spatial.quality(layer text, scope uuid, actor uuid, source_ids uuid[], result_wkts text[],
                                srid integer, coverage_wkt text) RETURNS jsonb
LANGUAGE sql STABLE AS $$
    WITH shapes AS (
        SELECT public.ST_UnaryUnion(public.ST_Collect(public.ST_GeomFromText(wkt,srid))) AS proposed,
               spatial.parse_shape(coverage_wkt,srid,'MultiPolygon') AS coverage
        FROM unnest(result_wkts) AS input(wkt)
    ), visible_neighbors AS (
        SELECT p.feature_id,p.shape FROM catalog.feature_read p JOIN gis.feature_registry f USING (feature_id)
        CROSS JOIN shapes s
        WHERE p.layer_id=layer AND NOT f.archived AND NOT (p.feature_id=ANY(source_ids))
          AND p.shape && coalesce(s.coverage,s.proposed)
          AND review.can_use(actor,scope,layer,p.feature_id,'View')
          AND public.ST_IsValid(p.shape)
    ), overlap AS (
        SELECT count(*) FILTER (WHERE intersection_area>1e-6) AS count,
               coalesce(sum(intersection_area) FILTER (WHERE intersection_area>1e-6),0) AS area
        FROM (SELECT public.ST_Area(public.ST_Intersection(s.proposed,n.shape)) AS intersection_area
              FROM visible_neighbors n CROSS JOIN shapes s WHERE public.ST_Intersects(s.proposed,n.shape)) o
    ), gap AS (
        SELECT public.ST_Area(public.ST_Difference(s.coverage,coalesce((
            SELECT public.ST_UnaryUnion(public.ST_Collect(g)) FROM (
                SELECT s.proposed AS g UNION ALL SELECT n.shape FROM visible_neighbors n
            ) covered
        ),public.ST_GeomFromText('POLYGON EMPTY',srid)))) AS area FROM shapes s
    )
    SELECT to_jsonb(ARRAY(
        SELECT message FROM (
            SELECT jsonb_build_object('code','overlap','severity','warning','areaSquareMetres',o.area,'featureCount',o.count,
                'message','The proposed geometry overlaps approved features in the selected scope.') AS message
            FROM overlap o WHERE o.count>0
            UNION ALL
            SELECT jsonb_build_object('code','coverageGap','severity','warning','areaSquareMetres',g.area,
                'message','The supplied coverage boundary contains uncovered area.') FROM gap g WHERE g.area>1e-6
        ) warnings
    ));
$$;

CREATE TABLE review.spatial_edits (
    request_id uuid PRIMARY KEY REFERENCES review.change_requests,
    operation text NOT NULL CHECK (operation IN ('draw','vertices','reshape','replace','move','rotate','split','merge','attributes','multipart','holes')),
    details jsonb NOT NULL CHECK (jsonb_typeof(details)='object')
);

CREATE TRIGGER guard_spatial_edits BEFORE INSERT OR UPDATE OR DELETE ON review.spatial_edits
FOR EACH ROW EXECUTE FUNCTION review.guard_draft_changes();

CREATE FUNCTION review.spatial_decision(target uuid) RETURNS jsonb
LANGUAGE sql STABLE AS $$
    SELECT jsonb_build_object('operation',e.operation,'details',e.details,'lineage',coalesce((
        SELECT jsonb_agg(jsonb_build_object('parentFeatureId',l.parent_feature_id,'childFeatureId',l.child_feature_id)
                         ORDER BY l.parent_feature_id,l.child_feature_id)
        FROM review.feature_lineage l WHERE l.request_id=target
    ),'[]'::jsonb))
    FROM review.spatial_edits e WHERE e.request_id=target;
$$;

CREATE FUNCTION review.publish_spatial_lineage() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
BEGIN
    IF EXISTS (SELECT FROM review.spatial_edits s WHERE s.request_id=NEW.request_id AND s.operation IN ('split','merge')) THEN
        INSERT INTO review.feature_lineage (request_id,parent_feature_id,child_feature_id)
        SELECT NEW.request_id,p.feature_id,created.feature_id
        FROM review.change_items p
        JOIN review.change_items c ON c.request_id=p.request_id AND c.operation='create'
        JOIN review.published_creations created ON created.item_id=c.item_id
        WHERE p.request_id=NEW.request_id AND p.operation='archive';
    END IF;
    RETURN NULL;
END $$;

CREATE TRIGGER publish_spatial_lineage AFTER UPDATE OF status ON review.change_requests
FOR EACH ROW WHEN (NEW.status='approved' AND OLD.status='submitted')
EXECUTE FUNCTION review.publish_spatial_lineage();

DO $$
BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        GRANT USAGE ON SCHEMA spatial TO hayyiz_api;
        GRANT SELECT,INSERT ON review.spatial_edits TO hayyiz_api;
        GRANT SELECT ON review.feature_lineage TO hayyiz_api;
    END IF;
END $$;
