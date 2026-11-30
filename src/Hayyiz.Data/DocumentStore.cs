using Microsoft.EntityFrameworkCore;

namespace Hayyiz.Data;

public sealed record DocumentUpload(
    Guid UploadKey, string OriginalFilename, string ContentType, byte[] Content, DateOnly? DocumentDate = null);

public sealed record DocumentVersionInfo(
    Guid DocumentId, int VersionNo, string Title, int SizeBytes, string Sha256Hex,
    Guid UploadedBy, DateTime UploadedAt, string OriginalFilename, string ContentType, DateOnly? DocumentDate);

public sealed class DocumentStore(HayyizDbContext database)
{
    public async Task<Guid> CreateFeatureDocumentAsync(Guid featureId, Guid actor, string title, DocumentUpload upload,
        CancellationToken token = default)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        await RequireFeatureUploadAsync(featureId, actor, token);
        var documentId = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.documents (document_id, context, title, created_by)
                VALUES ({documentId}, 'feature', {title}, {actor});
            INSERT INTO docs.feature_documents (feature_id, document_id) VALUES ({featureId}, {documentId});
            """, token);
        await AppendAsync(documentId, actor, upload, token);
        await tx.CommitAsync(token);
        return documentId;
    }

    public async Task<Guid> CreateMessageDocumentAsync(Guid messageId, Guid actor, string title, DocumentUpload upload,
        CancellationToken token = default)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var documentId = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.documents (document_id, context, title, created_by)
                VALUES ({documentId}, 'message', {title}, {actor});
            INSERT INTO chat.message_documents (message_id, document_id) VALUES ({messageId}, {documentId});
            """, token);
        await AppendAsync(documentId, actor, upload, token);
        await tx.CommitAsync(token);
        return documentId;
    }

    public async Task<int> AppendFeatureVersionAsync(Guid featureId, Guid documentId, Guid actor, DocumentUpload upload,
        CancellationToken token = default)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        await RequireFeatureUploadAsync(featureId, actor, token);
        if (!await database.Database.SqlQuery<bool>($"""
                SELECT EXISTS (
                    SELECT 1 FROM docs.feature_documents WHERE feature_id={featureId} AND document_id={documentId}
                ) AS "Value"
                """).SingleAsync(token))
            throw new KeyNotFoundException("The document is outside the requested feature.");
        var version = await AppendAsync(documentId, actor, upload, token);
        await tx.CommitAsync(token);
        return version;
    }

    public Task<List<DocumentVersionInfo>> ListFeatureVersionsAsync(Guid featureId, Guid actor,
        CancellationToken token = default) =>
        database.Database.SqlQuery<DocumentVersionInfo>($"""
            SELECT document_id AS "DocumentId", version_no AS "VersionNo", title AS "Title", uploaded_by AS "UploadedBy",
                   uploaded_at AS "UploadedAt", original_filename AS "OriginalFilename", content_type AS "ContentType",
                   document_date AS "DocumentDate", size_bytes AS "SizeBytes", sha256_hex AS "Sha256Hex"
            FROM docs.feature_document_versions v
            WHERE v.feature_id={featureId} AND docs.feature_has_grant({featureId}, {actor}, 'View')
            ORDER BY linked_at DESC, document_id DESC, version_no DESC
            """).ToListAsync(token);

    public Task<List<DocumentVersionInfo>> ListMessageVersionsAsync(Guid conversationId, Guid messageId, Guid actor,
        CancellationToken token = default) =>
        database.Database.SqlQuery<DocumentVersionInfo>($"""
            SELECT document_id AS "DocumentId", version_no AS "VersionNo", title AS "Title", uploaded_by AS "UploadedBy",
                   uploaded_at AS "UploadedAt", original_filename AS "OriginalFilename", content_type AS "ContentType",
                   document_date AS "DocumentDate", size_bytes AS "SizeBytes", sha256_hex AS "Sha256Hex"
            FROM chat.message_document_versions v
            WHERE v.conversation_id={conversationId} AND v.message_id={messageId} AND EXISTS (
                SELECT 1 FROM chat.members m JOIN auth.users u ON u."Id"=m.user_id
                WHERE m.conversation_id={conversationId} AND m.user_id={actor} AND u."IsActive"
            )
            ORDER BY document_id DESC, version_no DESC
            """).ToListAsync(token);

    private Task<int> AppendAsync(Guid documentId, Guid actor, DocumentUpload upload, CancellationToken token) =>
        database.Database.SqlQuery<int>($"""
            SELECT docs.append_version({documentId}, {actor}, {upload.UploadKey}, {upload.OriginalFilename},
                {upload.ContentType}, {upload.Content}, {upload.DocumentDate}) AS "Value"
            """).SingleAsync(token);

    private async Task RequireFeatureUploadAsync(Guid feature, Guid actor, CancellationToken token)
    {
        if (!await database.Database.SqlQuery<bool>($"""
                SELECT docs.feature_has_grant({feature}, {actor}, 'UploadDocument') AS "Value"
                """).SingleAsync(token))
            throw new UnauthorizedAccessException("No upload grant for the requested feature.");
    }
}
