using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public sealed record BackfillEstimate(long Versions, long Bytes);
public sealed class LegacyBackfill(ACUDDbContext database, IntakeStorage storage)
{
    public async Task<BackfillEstimate> EstimateAsync(Guid actor, string rootId, CancellationToken token) =>
        await Candidates(actor, rootId).GroupBy(_ => 1)
            .Select(group => new BackfillEstimate(group.LongCount(), group.Sum(row => (long)row.SizeBytes)))
            .SingleOrDefaultAsync(token) ?? new BackfillEstimate(0, 0);

    public async Task<int> EnqueueAsync(Guid actor, string rootId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992,603)",token);
        var versions = await Candidates(actor, rootId).OrderBy(row => row.DocumentId).ThenBy(row => row.VersionNo)
            .Take(25).ToListAsync(token);
        foreach (var version in versions)
        {
            var proposedFolder = $"{StoragePath.Segment(version.UserName,65)}_{version.UploadedBy:N}";
            var proposedDocument = $"{version.CreatedDate}_{StoragePath.Segment(version.Title,80)}_LEGACY_D{version.DocumentId:N}";
            await database.Database.ExecuteSqlAsync($"""
                INSERT INTO docs.mirror_folder_names VALUES ({version.UploadedBy},{proposedFolder})
                ON CONFLICT (user_id) DO NOTHING;
                INSERT INTO docs.mirror_document_names VALUES ({version.DocumentId},{proposedDocument})
                ON CONFLICT (document_id) DO NOTHING;
                INSERT INTO docs.share_copies (document_id,version_no,root_id,relative_path)
                SELECT {version.DocumentId},{version.VersionNo},{rootId},
                    p.folder_name || '/' || d.folder_name || '/' || {$"v{version.VersionNo:D4}/{StoragePath.Filename(version.OriginalFilename)}"}
                FROM docs.mirror_folder_names p CROSS JOIN docs.mirror_document_names d
                WHERE p.user_id={version.UploadedBy} AND d.document_id={version.DocumentId}
                ON CONFLICT (document_id,version_no,root_id) DO NOTHING;
                """,token);
        }
        await transaction.CommitAsync(token);
        return versions.Count;
    }

    private IQueryable<LegacyVersion> Candidates(Guid actor, string rootId) => database.Database.SqlQuery<LegacyVersion>($"""
        SELECT v.document_id AS "DocumentId",v.version_no AS "VersionNo",v.uploaded_by AS "UploadedBy",
            v.original_filename AS "OriginalFilename",u."UserName" AS "UserName",d.title AS "Title",
            to_char(d.created_at AT TIME ZONE 'Africa/Cairo','YYYY-MM-DD') AS "CreatedDate",v.size_bytes AS "SizeBytes"
        FROM docs.document_versions v JOIN docs.documents d USING (document_id)
        JOIN docs.feature_documents link USING (document_id)
        JOIN gis.feature_registry f USING (feature_id)
        JOIN auth.users u ON u."Id"=v.uploaded_by
        JOIN docs.mirror_roots r ON r.root_id={rootId} AND r.enabled
        WHERE NOT f.archived
            AND operations.version_available(v.document_id,v.version_no)
            AND NOT EXISTS (SELECT FROM operations.ticket_sources s WHERE s.document_id=v.document_id AND s.version_no=v.version_no)
            AND NOT EXISTS (SELECT FROM docs.share_copies copy WHERE copy.document_id=v.document_id AND copy.version_no=v.version_no)
            AND EXISTS (SELECT FROM auth.feature_scopes s WHERE s.feature_id=f.feature_id)
            AND NOT EXISTS (
                SELECT FROM auth.feature_scopes s WHERE s.feature_id=f.feature_id AND (
                    NOT EXISTS (SELECT FROM auth.effective_grants g
                        WHERE g.user_id={actor} AND g.layer_id=f.layer_id AND g.scope_id=s.scope_id AND g.action='ManageUsers')
                    OR NOT ((r.root_id='local-development' AND r.root_id={storage.DefaultRootId}) OR EXISTS (
                        SELECT FROM docs.mirror_destinations dest WHERE dest.root_id=r.root_id
                            AND dest.scope_id=s.scope_id AND (dest.user_id IS NULL OR dest.user_id=v.uploaded_by)
                    ))
                )
            )
        """);

    private sealed record LegacyVersion(Guid DocumentId,int VersionNo,Guid UploadedBy,string OriginalFilename,
        string UserName,string Title,string CreatedDate,int SizeBytes);
}
