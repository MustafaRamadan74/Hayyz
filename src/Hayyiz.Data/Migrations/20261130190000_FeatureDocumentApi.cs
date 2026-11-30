using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130190000_FeatureDocumentApi")]
public sealed class FeatureDocumentApi : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Plan the context-specific checks separately so feature uploads need no chat privileges.
        CREATE OR REPLACE FUNCTION docs.append_version(
            target_document uuid, actor uuid, request_key uuid, filename text,
            media_type text, file_bytes bytea, business_date date
        ) RETURNS integer LANGUAGE plpgsql AS $$
        DECLARE
            current_version integer;
            existing_version integer;
            same_upload boolean;
            document_context text;
        BEGIN
            SELECT d.last_version, d.context INTO STRICT current_version, document_context
            FROM docs.documents d WHERE d.document_id = target_document FOR UPDATE;

            IF document_context = 'feature' THEN
                IF NOT EXISTS (SELECT 1 FROM docs.feature_documents f WHERE f.document_id = target_document) THEN
                    RAISE EXCEPTION 'Feature link is required' USING ERRCODE = '23503';
                END IF;
            ELSIF document_context = 'message' THEN
                IF NOT EXISTS (
                    SELECT 1 FROM chat.message_documents attachment
                    JOIN chat.messages message USING (message_id)
                    JOIN chat.members member ON member.conversation_id = message.conversation_id
                    JOIN auth.users u ON u."Id" = member.user_id AND u."IsActive"
                    WHERE attachment.document_id = target_document AND member.user_id = actor AND message.sender_id = actor
                ) THEN
                    RAISE EXCEPTION 'Only the sending conversation member can upload' USING ERRCODE = '42501';
                END IF;
            END IF;

            SELECT v.version_no, v.uploaded_by IS NOT DISTINCT FROM actor
                AND (v.original_filename, v.content_type, v.document_date, v.size_bytes, v.sha256)
                    IS NOT DISTINCT FROM (filename, media_type, business_date, octet_length(file_bytes), sha256(file_bytes))
            INTO existing_version, same_upload
            FROM docs.document_versions v WHERE v.document_id = target_document AND v.upload_key = request_key;
            IF FOUND THEN
                IF NOT same_upload THEN
                    RAISE EXCEPTION 'Upload key is already in use' USING ERRCODE = '23505';
                END IF;
                RETURN existing_version;
            END IF;

            current_version := current_version + 1;
            INSERT INTO docs.document_versions
                (document_id, version_no, upload_key, uploaded_by, original_filename, content_type, document_date, content)
            VALUES (target_document, current_version, request_key, actor, filename, media_type, business_date, file_bytes);
            UPDATE docs.documents SET last_version = current_version WHERE document_id = target_document;
            RETURN current_version;
        END $$;

        CREATE INDEX document_versions_initial_upload_idx
            ON docs.document_versions (uploaded_by, upload_key) WHERE version_no=1;

        DO $$
        BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
                GRANT SELECT, INSERT, UPDATE (last_version) ON docs.documents TO hayyiz_api;
                GRANT SELECT, INSERT ON docs.feature_documents, docs.document_versions TO hayyiz_api;
                GRANT SELECT ON docs.feature_document_versions TO hayyiz_api;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Feature document API access and its index use forward migrations.");
}
