SELECT jsonb_build_object(
    'geometry', (SELECT jsonb_build_object('id', p.feature_id,'version',r.version,'ewkb',encode(ST_AsEWKB(p."Shape"),'hex'))
        FROM gis.cp_parcel p JOIN gis.feature_registry r USING (feature_id)
        JOIN demo.feature_keys k USING (feature_id) WHERE k.fixture_key='parcel-a-21'),
    'document_versions', (
        SELECT jsonb_agg(jsonb_build_object('version', v.version_no,'filename',v.original_filename,
            'stored',encode(v.sha256,'hex'),'content',encode(sha256(v.content),'hex'),'size',v.size_bytes)
            ORDER BY v.version_no)
        FROM docs.document_versions v WHERE v.document_id='a6500000-0000-4000-8000-000000000004'
    ),
    'message', (SELECT jsonb_build_object(
            'id',m.message_id,'conversation',m.conversation_id,'sender',m.sender_id,
            'body_hash',encode(sha256(convert_to(m.body,'UTF8')),'hex'),
            'document',a.document_id,'content',encode(sha256(v.content),'hex'),'stored',encode(v.sha256,'hex'))
        FROM chat.messages m JOIN chat.message_documents a USING (message_id)
        JOIN docs.document_versions v USING (document_id)
        WHERE m.message_id='a6410000-0000-4000-8000-000000000001' AND v.version_no=1)
)::text;
