using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261201130000_DirectMessages")]
public sealed class DirectMessages : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE chat.direct_pairs (
            conversation_id uuid PRIMARY KEY REFERENCES chat.conversations,
            first_user uuid NOT NULL,
            second_user uuid NOT NULL,
            UNIQUE (first_user, second_user),
            CHECK (first_user < second_user),
            FOREIGN KEY (conversation_id, first_user) REFERENCES chat.members,
            FOREIGN KEY (conversation_id, second_user) REFERENCES chat.members
        );
        INSERT INTO chat.direct_pairs
        SELECT conversation_id, (array_agg(user_id ORDER BY user_id))[1], (array_agg(user_id ORDER BY user_id))[2]
        FROM chat.members GROUP BY conversation_id HAVING count(*)=2
        ORDER BY conversation_id ON CONFLICT (first_user, second_user) DO NOTHING;

        ALTER TABLE chat.messages ADD COLUMN position bigint GENERATED ALWAYS AS IDENTITY;
        CREATE UNIQUE INDEX message_position ON chat.messages (conversation_id, position);
        ALTER TABLE chat.messages ADD COLUMN request_digest text;
        ALTER TABLE chat.members ADD COLUMN read_position bigint NOT NULL DEFAULT 0;
        CREATE TABLE chat.feature_links (
            message_id uuid PRIMARY KEY REFERENCES chat.messages,
            feature_id uuid NOT NULL,
            document_id uuid NOT NULL,
            version_no integer NOT NULL,
            FOREIGN KEY (feature_id, document_id) REFERENCES docs.feature_documents,
            FOREIGN KEY (document_id, version_no) REFERENCES docs.document_versions
        );
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
                GRANT USAGE ON SCHEMA chat TO hayyiz_api;
                GRANT SELECT, INSERT ON chat.conversations, chat.members, chat.messages,
                    chat.direct_pairs, chat.message_documents, chat.feature_links TO hayyiz_api;
                GRANT UPDATE (read_position) ON chat.members TO hayyiz_api;
                GRANT SELECT ON chat.message_document_versions TO hayyiz_api;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Direct messages use forward migrations.");
}
