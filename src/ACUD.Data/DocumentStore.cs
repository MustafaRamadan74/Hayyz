using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public sealed record DocumentUpload(
    Guid UploadKey, string OriginalFilename, string ContentType, byte[] Content, DateOnly? DocumentDate = null);

public sealed record DocumentVersionInfo(
    Guid DocumentId, int VersionNo, string Title, int SizeBytes, string Sha256Hex,
    Guid UploadedBy, DateTime UploadedAt, string OriginalFilename, string ContentType, DateOnly? DocumentDate)
{
    [NotMapped] public Guid? TicketId { get; init; }
    [NotMapped] public string? MirrorStatus { get; init; }
}

public sealed record DocumentContent(string OriginalFilename, string ContentType, byte[] Content);

public sealed class UploadKeyConflictException() : Exception("The upload key is bound to a different request.");

public sealed class DocumentStore(ACUDDbContext database)
{
    private const string VersionMetadata = """
        v.document_id AS "DocumentId", v.version_no AS "VersionNo", v.title AS "Title", v.size_bytes AS "SizeBytes",
        v.sha256_hex AS "Sha256Hex", v.uploaded_by AS "UploadedBy", v.uploaded_at AS "UploadedAt",
        v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.document_date AS "DocumentDate"
        """;

    public async Task<Guid> CreateFeatureDocumentAsync(Guid featureId, Guid actor, string title, DocumentUpload upload,
        CancellationToken token = default)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var result = await CreateFeatureVersionAsync(featureId, actor, title, upload, token);
        await tx.CommitAsync(token);
        return result.DocumentId;
    }

    internal async Task<(Guid DocumentId, bool Created)> CreateFeatureVersionAsync(Guid featureId, Guid actor,
        string title, DocumentUpload upload, CancellationToken token)
    {
        var lockKey = $"feature-document:{featureId:D}:{actor:D}:{upload.UploadKey:D}";
        await database.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
        await RequireFeatureUploadAsync(featureId, actor, token);
        var initialUploads = await database.Database.SqlQuery<InitialUpload>($"""
            SELECT v.document_id AS "DocumentId", d.title AS "Title"
            FROM docs.document_versions v
            JOIN docs.feature_documents f USING (document_id)
            JOIN docs.documents d USING (document_id)
            WHERE f.feature_id={featureId} AND v.version_no=1 AND v.uploaded_by={actor} AND v.upload_key={upload.UploadKey}
            LIMIT 2
            """).ToListAsync(token);
        // Before the feature API, upload keys were unique only within a document.
        if (initialUploads.Count > 1)
            throw new UploadKeyConflictException();
        if (initialUploads.Count == 1)
        {
            var existing = initialUploads[0];
            if (existing.Title != title)
                throw new UploadKeyConflictException();
            await AppendAsync(existing.DocumentId, actor, upload, token);
            return (existing.DocumentId, false);
        }

        var documentId = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.documents (document_id, context, title, created_by)
                VALUES ({documentId}, 'feature', {title}, {actor});
            INSERT INTO docs.feature_documents (feature_id, document_id) VALUES ({featureId}, {documentId});
            """, token);
        await AppendAsync(documentId, actor, upload, token);
        return (documentId, true);
    }

    public async Task<Guid> CreateMessageDocumentAsync(Guid messageId, Guid actor, string title, DocumentUpload upload,
        CancellationToken token = default)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var documentId = await AddMessageDocumentAsync(messageId, actor, title, upload, token);
        await tx.CommitAsync(token);
        return documentId;
    }

    internal async Task<Guid> AddMessageDocumentAsync(Guid messageId, Guid actor, string title, DocumentUpload upload,
        CancellationToken token)
    {
        var documentId = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.documents (document_id, context, title, created_by)
                VALUES ({documentId}, 'message', {title}, {actor});
            INSERT INTO chat.message_documents (message_id, document_id) VALUES ({messageId}, {documentId});
            """, token);
        await AppendAsync(documentId, actor, upload, token);
        return documentId;
    }

    public async Task<int> AppendFeatureVersionAsync(Guid featureId, Guid documentId, Guid actor, DocumentUpload upload,
        CancellationToken token = default)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        await RequireFeatureUploadAsync(featureId, actor, token);
        if (!await HasFeatureDocumentAsync(featureId, documentId, token))
            throw new KeyNotFoundException("The document is outside the requested feature.");
        var version = await AppendAsync(documentId, actor, upload, token);
        await tx.CommitAsync(token);
        return version;
    }

    public Task<bool> CanUploadAsync(Guid featureId, Guid actor, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM gis.feature_registry f WHERE f.feature_id={featureId} AND NOT f.archived
                AND docs.feature_has_grant(f.feature_id,{actor},'View')
                AND docs.feature_has_grant(f.feature_id,{actor},'UploadDocument')
            ) AS "Value"
            """).SingleAsync(token);

    public Task<bool> HasFeatureDocumentAsync(Guid featureId, Guid documentId, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM docs.feature_documents WHERE feature_id={featureId} AND document_id={documentId}
            ) AS "Value"
            """).SingleAsync(token);

    public Task<List<DocumentVersionInfo>> ListDocumentsAsync(Guid featureId, Guid actor, int page, int size,
        CancellationToken token) =>
        database.Database.SqlQueryRaw<DocumentVersionInfo>($$"""
            SELECT {{VersionMetadata}}
            FROM docs.feature_document_versions v JOIN docs.documents d ON d.document_id=v.document_id
            JOIN gis.feature_registry f ON f.feature_id=v.feature_id
            WHERE v.feature_id={0} AND NOT f.archived
                AND docs.feature_has_grant(f.feature_id,{1},'View')
                AND EXISTS (
                    SELECT 1 FROM docs.document_versions dv
                    WHERE dv.document_id=v.document_id AND dv.version_no=v.version_no AND dv.content IS NOT NULL
                )
                AND NOT EXISTS (
                    SELECT 1 FROM operations.document_archive_entries ae
                    WHERE ae.document_id=v.document_id AND ae.version_no=v.version_no AND ae.restored_at IS NULL
                )
                AND NOT EXISTS (
                    SELECT 1 FROM docs.feature_document_versions newer
                    JOIN docs.document_versions ndv ON ndv.document_id=newer.document_id AND ndv.version_no=newer.version_no
                    WHERE newer.document_id=v.document_id AND newer.version_no>v.version_no AND ndv.content IS NOT NULL
                        AND NOT EXISTS (
                            SELECT 1 FROM operations.document_archive_entries ae
                            WHERE ae.document_id=newer.document_id AND ae.version_no=newer.version_no AND ae.restored_at IS NULL
                        )
                )
            ORDER BY v.linked_at DESC, v.document_id DESC
            LIMIT {2} OFFSET {3}
            """, featureId, actor, size, (page - 1) * size).ToListAsync(token);

    public Task<List<DocumentVersionInfo>> ListDocumentVersionsAsync(Guid featureId, Guid documentId, Guid actor,
        int page, int size, CancellationToken token) =>
        database.Database.SqlQueryRaw<DocumentVersionInfo>($$"""
            SELECT {{VersionMetadata}}
            FROM docs.feature_document_versions v JOIN gis.feature_registry f ON f.feature_id=v.feature_id
            WHERE v.feature_id={0} AND v.document_id={1}
                AND NOT f.archived AND docs.feature_has_grant(f.feature_id,{2},'View')
                AND EXISTS (
                    SELECT 1 FROM docs.document_versions dv
                    WHERE dv.document_id=v.document_id AND dv.version_no=v.version_no AND dv.content IS NOT NULL
                )
                AND NOT EXISTS (
                    SELECT 1 FROM operations.document_archive_entries ae
                    WHERE ae.document_id=v.document_id AND ae.version_no=v.version_no AND ae.restored_at IS NULL
                )
            ORDER BY v.version_no DESC LIMIT {3} OFFSET {4}
            """, featureId, documentId, actor, size, (page - 1) * size).ToListAsync(token);

    public Task<DocumentVersionInfo?> ReadMetadataAsync(Guid featureId, Guid documentId, int version, Guid actor,
        CancellationToken token) =>
        database.Database.SqlQueryRaw<DocumentVersionInfo>($$"""
            SELECT {{VersionMetadata}}
            FROM docs.feature_document_versions v JOIN gis.feature_registry f ON f.feature_id=v.feature_id
            WHERE v.feature_id={0} AND v.document_id={1} AND v.version_no={2}
                AND NOT f.archived AND docs.feature_has_grant(f.feature_id,{3},'View')
                AND EXISTS (
                    SELECT 1 FROM docs.document_versions dv
                    WHERE dv.document_id=v.document_id AND dv.version_no=v.version_no AND dv.content IS NOT NULL
                )
                AND NOT EXISTS (
                    SELECT 1 FROM operations.document_archive_entries ae
                    WHERE ae.document_id=v.document_id AND ae.version_no=v.version_no AND ae.restored_at IS NULL
                )
            """, featureId, documentId, version, actor).SingleOrDefaultAsync(token);

    public Task<DocumentContent?> ReadVersionContentAsync(Guid featureId, Guid documentId, int version, Guid actor,
        CancellationToken token) =>
        database.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.content AS "Content"
            FROM docs.document_versions v JOIN docs.feature_documents link USING (document_id)
            JOIN gis.feature_registry f USING (feature_id)
            WHERE f.feature_id={featureId} AND v.document_id={documentId} AND v.version_no={version}
                AND NOT f.archived AND v.content IS NOT NULL
                AND docs.feature_has_grant(f.feature_id,{actor},'View')
                AND NOT EXISTS (
                    SELECT 1 FROM operations.document_archive_entries ae
                    WHERE ae.document_id=v.document_id AND ae.version_no=v.version_no AND ae.restored_at IS NULL
                )
            """).SingleOrDefaultAsync(token);

    public Task<DocumentContent?> ReadReviewVersionAsync(Guid requestId, Guid featureId, Guid documentId, int version,
        Guid actor, CancellationToken token) =>
        database.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.content AS "Content"
            FROM docs.document_versions v JOIN docs.feature_documents link USING (document_id)
            JOIN review.change_items i ON i.feature_id=link.feature_id
            WHERE i.request_id={requestId} AND link.feature_id={featureId}
                AND v.document_id={documentId} AND v.version_no={version}
                AND v.content IS NOT NULL
                AND review.request_access(i.request_id,{actor})
                AND docs.feature_has_grant(link.feature_id,{actor},'View')
                AND NOT EXISTS (
                    SELECT 1 FROM operations.document_archive_entries ae
                    WHERE ae.document_id=v.document_id AND ae.version_no=v.version_no AND ae.restored_at IS NULL
                )
            """).SingleOrDefaultAsync(token);

    public Task<List<DocumentVersionInfo>> ListFeatureVersionsAsync(Guid featureId, Guid actor,
        CancellationToken token = default) =>
        database.Database.SqlQuery<DocumentVersionInfo>($"""
            SELECT document_id AS "DocumentId", version_no AS "VersionNo", title AS "Title", uploaded_by AS "UploadedBy",
                   uploaded_at AS "UploadedAt", original_filename AS "OriginalFilename", content_type AS "ContentType",
                   document_date AS "DocumentDate", size_bytes AS "SizeBytes", sha256_hex AS "Sha256Hex"
            FROM docs.feature_document_versions v
            WHERE v.feature_id={featureId} AND docs.feature_has_grant({featureId}, {actor}, 'View')
                AND EXISTS (
                    SELECT 1 FROM docs.document_versions dv
                    WHERE dv.document_id=v.document_id AND dv.version_no=v.version_no AND dv.content IS NOT NULL
                )
                AND NOT EXISTS (
                    SELECT 1 FROM operations.document_archive_entries ae
                    WHERE ae.document_id=v.document_id AND ae.version_no=v.version_no AND ae.restored_at IS NULL
                )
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

    internal Task<int> AppendAsync(Guid documentId, Guid actor, DocumentUpload upload, CancellationToken token) =>
        database.Database.SqlQuery<int>($"""
            SELECT docs.append_version({documentId}, {actor}, {upload.UploadKey}, {upload.OriginalFilename},
                {upload.ContentType}, {upload.Content}, {upload.DocumentDate}) AS "Value"
            """).SingleAsync(token);

    private async Task RequireFeatureUploadAsync(Guid feature, Guid actor, CancellationToken token)
    {
        if (!await CanUploadAsync(feature, actor, token))
            throw new UnauthorizedAccessException("No upload grant for the requested feature.");
    }

    private sealed record InitialUpload(Guid DocumentId, string Title);
}
