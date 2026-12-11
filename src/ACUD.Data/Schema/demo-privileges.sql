GRANT USAGE ON SCHEMA auth, catalog, gis, records, review, audit, docs, chat, imports, demo TO hayyiz_seed;
DO $$ BEGIN
    IF to_regprocedure('catalog.normalize_ar(text)') IS NOT NULL THEN
        GRANT EXECUTE ON FUNCTION catalog.normalize_ar(text) TO hayyiz_seed;
    END IF;
END $$;
GRANT SELECT, INSERT, UPDATE ON auth.users TO hayyiz_seed;
GRANT USAGE ON SCHEMA ref TO hayyiz_seed;
GRANT SELECT ON auth.roles, auth.user_claims, auth.user_logins, auth.user_tokens, catalog.layers,
    ref.primary_use TO hayyiz_seed;
GRANT SELECT, INSERT ON auth.user_roles, auth.scopes, auth.access_grants, auth.feature_scopes TO hayyiz_seed;
GRANT SELECT, INSERT ON gis.cp_parcel, gis.au_cluster, gis.au_setback_area, gis.au_gross_land_area, gis.au_district_project TO hayyiz_seed;
GRANT UPDATE (project_name) ON gis.cp_parcel TO hayyiz_seed;
GRANT SELECT, INSERT, UPDATE (version) ON gis.feature_registry TO hayyiz_seed;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA gis, audit TO hayyiz_seed;
GRANT INSERT ON audit.events TO hayyiz_seed;
GRANT SELECT, INSERT ON records.sheets, records.sheet_rows, records.feature_sheet_rows,
    review.change_items, review.base_versions, chat.conversations, chat.members, chat.direct_pairs, chat.messages, chat.message_documents,
    docs.feature_documents, imports.jobs, imports.proposed_layer_fields, imports.staged_features,
    demo.feature_keys, demo.completed_bundles TO hayyiz_seed;
GRANT SELECT, INSERT, UPDATE (status, reviewer_id, decided_at, decision_reason) ON review.change_requests TO hayyiz_seed;
GRANT SELECT, INSERT, UPDATE (last_version) ON docs.documents TO hayyiz_seed;
GRANT SELECT, INSERT, UPDATE (uploaded_at) ON docs.document_versions TO hayyiz_seed;
DO $$ BEGIN
    IF to_regclass('docs.mirror_destinations') IS NOT NULL THEN
        GRANT SELECT, INSERT ON docs.mirror_destinations TO hayyiz_seed;
    END IF;
    IF to_regprocedure('demo.ensure_city_domain()') IS NOT NULL THEN
        GRANT EXECUTE ON FUNCTION demo.ensure_city_domain() TO hayyiz_seed;
    END IF;
END $$;
