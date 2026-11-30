using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130110000_DocumentsImportsAndChat")]
public sealed class DocumentsImportsAndChat : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(DocumentsImportsAndChat).Assembly
            .GetManifestResourceStream("Hayyiz.Data.Schema.content-v1.sql")
            ?? throw new InvalidOperationException("Missing content migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP VIEW docs.feature_document_versions, chat.message_document_versions, docs.document_version_metadata;
        DROP FUNCTION docs.append_version(uuid, uuid, uuid, text, text, bytea, date);
        DROP FUNCTION docs.feature_has_grant(uuid, uuid, text);
        DROP TABLE docs.feature_documents, chat.message_documents, docs.document_versions, docs.documents;
        DROP TABLE chat.messages, chat.members, chat.conversations;
        DROP SCHEMA docs;
        DROP SCHEMA chat;
        DROP TABLE imports.staged_features, imports.proposed_layer_fields, imports.jobs;
        """);
}
