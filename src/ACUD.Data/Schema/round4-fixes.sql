-- Round 4: Fix document visibility without FileMirrorWorker / ticket blocker & preserve removal archiving.
CREATE OR REPLACE FUNCTION docs.can_open_feature_version(feature uuid, document uuid, source_version int, actor uuid)
RETURNS boolean
LANGUAGE sql
STABLE
SET search_path = pg_catalog, docs, operations, auth, gis, pg_temp
AS $$
    SELECT EXISTS (
        SELECT 1
        FROM docs.document_versions dv
        WHERE dv.document_id = document
          AND dv.version_no = source_version
          AND dv.content IS NOT NULL
    )
    AND operations.version_available(document, source_version)
    AND docs.feature_has_grant(feature, actor, 'View');
$$;

REVOKE ALL ON FUNCTION docs.can_open_feature_version(uuid, uuid, int, uuid) FROM PUBLIC;

DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'hayyiz_api') THEN
        GRANT EXECUTE ON FUNCTION docs.can_open_feature_version(uuid, uuid, int, uuid) TO hayyiz_api;
    END IF;
END $$;
