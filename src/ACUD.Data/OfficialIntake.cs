using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public sealed record IntakeContext(Guid? FeatureId, string? LayerId, Guid? ScopeId, Guid[] FeatureIds, string? Area,
    string? Reason, int? ExpectedVersion, string? RootId = null);
public sealed record IntakeReceipt(Guid? TicketId, Guid DocumentId, int VersionNo, string MirrorStatus);
public sealed record PlannedSource(string RootId, string RelativePath, string Status);
public sealed class IntakeRevisionConflictException() : Exception("The source version changed before the upload.");
public sealed class IntakeCapacityException() : Exception("The source storage quota has been reached.");
public sealed class IntakeDestinationException() : Exception("No authorized storage destination is available.");

public sealed class OfficialIntake(ACUDDbContext database, DocumentStore documents, IntakeStorage storage)
{
    public async Task<IntakeReceipt> UploadAsync(IntakeContext context, Guid? documentId, Guid actor,
        string? title, DocumentUpload upload, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await database.Database.ExecuteSqlAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({$"official-intake:{actor:D}:{upload.UploadKey:D}"}, 0))
            """, token);
        await RequireContextAsync(context, actor, token);

        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            context, documentId, title, upload.OriginalFilename, upload.ContentType, upload.DocumentDate,
            ContentHash = Convert.ToHexString(SHA256.HashData(upload.Content))
        }));
        var prior = await database.Database.SqlQuery<PriorIntake>($"""
            SELECT ticket_id AS "TicketId", document_id AS "DocumentId", version_no AS "VersionNo",
                   request_hash AS "RequestHash"
            FROM operations.intake_requests WHERE actor_id={actor} AND upload_key={upload.UploadKey}
            """).SingleOrDefaultAsync(token);
        if (prior is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(hash, prior.RequestHash))
                throw new UploadKeyConflictException();
            return await ReadReceiptAsync(prior.DocumentId, prior.VersionNo, actor, token) ?? throw new KeyNotFoundException();
        }

        if (storage.MaxStoredSourceBytes is long quota)
        {
            await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992, 602)", token);
            var current = await database.Database.SqlQuery<long>($"""
                SELECT coalesce(sum(v.size_bytes),0) AS "Value" FROM docs.document_versions v
                JOIN operations.ticket_sources s USING (document_id,version_no)
                """).SingleAsync(token);
            if (current > quota - upload.Content.LongLength) throw new IntakeCapacityException();
        }

        var target = documentId ?? Guid.NewGuid();
        int version;
        if (documentId is null && context.FeatureId is Guid feature)
        {
            var result = await documents.CreateFeatureVersionAsync(feature, actor, title!, upload, token);
            target = result.DocumentId;
            version = 1;
            if (!result.Created)
                return new(null, target, version, "LegacyDatabaseOnly");
        }
        else
        {
            if (documentId is not null)
            {
                await RequireAppendAsync(context, target, actor, token);
                var last = await database.Database.SqlQuery<int>($"""
                    SELECT last_version AS "Value" FROM docs.documents WHERE document_id={target} FOR UPDATE
                    """).SingleAsync(token);
                var previous = await database.Database.SqlQuery<int?>($"""
                    SELECT version_no AS "Value" FROM docs.document_versions
                    WHERE document_id={target} AND upload_key={upload.UploadKey}
                    """).SingleOrDefaultAsync(token);
                if (previous is not null)
                {
                    await documents.AppendAsync(target, actor, upload, token);
                    return new(null, target, previous.Value, "LegacyDatabaseOnly");
                }
                if (context.ExpectedVersion is int expected && last != expected)
                    throw new IntakeRevisionConflictException();
            }
            else
            {
                var ext = Path.GetExtension(upload.OriginalFilename).ToLowerInvariant();
                var isMaster = context.FeatureId is null && context.FeatureIds.Length == 0 && string.IsNullOrWhiteSpace(context.Area);
                await database.Database.ExecuteSqlAsync($"""
                    INSERT INTO docs.documents (document_id,context,title,created_by,file_extension,is_master)
                    VALUES ({target},'planning',{title},{actor},{ext},{isMaster})
                    """, token);
            }
            version = await documents.AppendAsync(target, actor, upload, token);
        }

        var reason = string.IsNullOrWhiteSpace(context.Reason) ? "Official parcel document upload" : context.Reason;
        var ticket = await database.Database.SqlQuery<Guid>($"""
            SELECT operations.register_source({target},{version},{actor},{upload.UploadKey},{reason},
                {context.FeatureId},{context.LayerId},{context.ScopeId},{context.FeatureIds},
                CASE WHEN {context.Area}::text IS NULL THEN NULL
                ELSE ST_Multi(ST_SetSRID(ST_GeomFromGeoJSON({context.Area}::text),22992)) END) AS "Value"
            """).SingleAsync(token);

        if (context.FeatureId is null)
            await database.Database.ExecuteSqlAsync($"SELECT operations.queue_planning_review({ticket},{actor},{target},{version},{reason})", token);

        await PlanCopyAsync(ticket, target, version, actor, upload.OriginalFilename, context.RootId, token);
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO operations.intake_requests (actor_id,upload_key,request_hash,ticket_id,document_id,version_no)
            VALUES ({actor},{upload.UploadKey},{hash},{ticket},{target},{version})
            """, token);
        var receipt = await ReadReceiptAsync(target, version, actor, token)
            ?? throw new InvalidOperationException("The committed source must be visible to its uploader.");
        await transaction.CommitAsync(token);
        return receipt;
    }

    private async Task RequireContextAsync(IntakeContext context, Guid actor, CancellationToken token)
    {
        if (context.FeatureId is Guid feature)
        {
            if (!await documents.CanUploadAsync(feature, actor, token))
                throw new UnauthorizedAccessException();
            return;
        }
        if (!await database.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*)=2 FROM auth.effective_grants
                WHERE user_id={actor} AND layer_id={context.LayerId} AND scope_id={context.ScopeId}
                AND action IN ('View','UploadPlanningSource')) AS "Value"
            """).SingleAsync(token))
            throw new UnauthorizedAccessException();
    }

    private async Task RequireAppendAsync(IntakeContext context, Guid document, Guid actor, CancellationToken token)
    {
        if (!await database.Database.SqlQuery<bool>($"""
                SELECT operations.allow_document_append({document}) AS "Value"
                """).SingleAsync(token))
            throw new KeyNotFoundException();
        if (context.FeatureId is Guid feature)
        {
            if (!await documents.HasFeatureDocumentAsync(feature, document, token))
                throw new KeyNotFoundException();
            return;
        }
        if (!await database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM docs.documents d
                JOIN operations.ticket_sources s ON s.document_id=d.document_id AND s.version_no=d.last_version
                JOIN operations.tickets t USING (ticket_id)
                WHERE d.document_id={document} AND d.context='planning' AND t.layer_id={context.LayerId}
                  AND operations.can_open(t.ticket_id,{actor})
                  AND EXISTS (SELECT FROM operations.ticket_scopes ts
                              WHERE ts.ticket_id=t.ticket_id AND ts.scope_id={context.ScopeId})
            ) AS "Value"
            """).SingleAsync(token))
            throw new KeyNotFoundException();
    }

    public Task<IntakeReceipt?> ReadReceiptAsync(Guid document, int version, Guid actor, CancellationToken token) =>
        database.Database.SqlQuery<IntakeReceipt>($"""
            SELECT s.ticket_id AS "TicketId",v.document_id AS "DocumentId",v.version_no AS "VersionNo",
                COALESCE(c.status,CASE WHEN s.ticket_id IS NULL THEN 'LegacyDatabaseOnly' ELSE 'NeedsAttention' END) AS "MirrorStatus"
            FROM docs.document_versions v
            LEFT JOIN operations.ticket_sources s USING (document_id,version_no)
            LEFT JOIN docs.share_copies c USING (document_id,version_no)
            WHERE v.document_id={document} AND v.version_no={version}
                AND operations.version_available(v.document_id,v.version_no) AND (
                (s.ticket_id IS NOT NULL AND operations.can_open(s.ticket_id,{actor}))
                OR (s.ticket_id IS NULL AND EXISTS (
                    SELECT FROM docs.feature_documents link JOIN gis.feature_registry f USING (feature_id)
                    WHERE link.document_id=v.document_id AND NOT f.archived
                        AND docs.can_open_feature_version(f.feature_id,v.document_id,v.version_no,{actor})
                ))
            )
            ORDER BY c.root_id LIMIT 1
            """).SingleOrDefaultAsync(token);

    public async Task<List<DocumentVersionInfo>> IncludeReceiptsAsync(List<DocumentVersionInfo> versions, Guid actor,
        CancellationToken token)
    {
        if (versions.Count == 0) return versions;
        var documents = versions.Select(version => version.DocumentId).ToArray();
        var ordinals = versions.Select(version => version.VersionNo).ToArray();
        var receipts = await database.Database.SqlQuery<IntakeReceipt>($"""
            SELECT s.ticket_id AS "TicketId",v.document_id AS "DocumentId",v.version_no AS "VersionNo",
                COALESCE(c.status,CASE WHEN s.ticket_id IS NULL THEN 'LegacyDatabaseOnly' ELSE 'NeedsAttention' END) AS "MirrorStatus"
            FROM docs.document_versions v
            JOIN unnest({documents}::uuid[],{ordinals}::int[]) AS requested(document_id,version_no) USING (document_id,version_no)
            LEFT JOIN operations.ticket_sources s USING (document_id,version_no)
            LEFT JOIN LATERAL (
                SELECT status FROM docs.share_copies
                WHERE document_id=v.document_id AND version_no=v.version_no ORDER BY root_id LIMIT 1
            ) c ON true
            WHERE (s.ticket_id IS NOT NULL AND operations.can_open(s.ticket_id,{actor}))
                OR (s.ticket_id IS NULL AND EXISTS (
                    SELECT FROM docs.feature_documents link JOIN gis.feature_registry f USING (feature_id)
                    WHERE link.document_id=v.document_id AND NOT f.archived
                        AND docs.can_open_feature_version(f.feature_id,v.document_id,v.version_no,{actor})
                ))
            """).ToListAsync(token);
        var byVersion = receipts.ToDictionary(receipt => (receipt.DocumentId, receipt.VersionNo));
        return versions.Select(version =>
        {
            var receipt = byVersion.GetValueOrDefault((version.DocumentId, version.VersionNo));
            return version with { TicketId = receipt?.TicketId, MirrorStatus = receipt?.MirrorStatus ?? "LegacyDatabaseOnly" };
        }).ToList();
    }

    private async Task PlanCopyAsync(Guid ticket, Guid document, int version, Guid actor, string filename, string? desiredRoot,
        CancellationToken token)
    {
        var root = await database.Database.SqlQuery<string>($"""
            SELECT candidate.root_id AS "Value" FROM docs.mirror_roots candidate
            WHERE candidate.enabled AND ({desiredRoot}::text IS NULL OR candidate.root_id={desiredRoot})
              AND (candidate.root_id={storage.DefaultRootId} OR EXISTS (
                    SELECT FROM docs.mirror_destinations d WHERE d.root_id=candidate.root_id
                      AND (d.user_id={actor} OR d.user_id IS NULL)
              ))
              AND NOT EXISTS (
                  SELECT FROM operations.ticket_scopes s WHERE s.ticket_id={ticket} AND NOT EXISTS (
                      SELECT FROM docs.mirror_destinations d WHERE d.scope_id=s.scope_id
                        AND d.root_id=candidate.root_id AND (d.user_id={actor} OR d.user_id IS NULL)
                  ) AND NOT (candidate.root_id='local-development' AND {storage.DefaultRootId}='local-development')
              )
            ORDER BY CASE
                WHEN EXISTS (SELECT FROM docs.mirror_destinations d JOIN operations.ticket_scopes s USING (scope_id)
                      WHERE s.ticket_id={ticket} AND d.root_id=candidate.root_id AND d.preferred AND d.user_id={actor}) THEN 0
                WHEN EXISTS (SELECT FROM docs.mirror_destinations d JOIN operations.ticket_scopes s USING (scope_id)
                      WHERE s.ticket_id={ticket} AND d.root_id=candidate.root_id AND d.preferred AND d.user_id IS NULL) THEN 1
                WHEN candidate.root_id={storage.DefaultRootId} THEN 2 ELSE 3 END, candidate.root_id
            LIMIT 1
            """).SingleOrDefaultAsync(token);
        if (root is null)
            throw new IntakeDestinationException();

        var source = await database.Database.SqlQuery<FolderSource>($"""
            SELECT d.title AS "Title",u."UserName" AS "UserName",t.ticket_no AS "TicketNumber",
              to_char(d.created_at AT TIME ZONE 'Africa/Cairo','YYYY-MM-DD') AS "OpenedDate",
              COALESCE((SELECT p.attributes->>'parcel_number' FROM operations.ticket_features f JOIN catalog.feature_read p USING (feature_id)
                WHERE f.ticket_id=t.ticket_id ORDER BY f.feature_id LIMIT 1), t.layer_id) AS "Area",
              (SELECT string_agg(s.code,'-' ORDER BY s.code) FROM operations.ticket_scopes ts
                JOIN auth.scopes s USING (scope_id) WHERE ts.ticket_id=t.ticket_id) AS "Scope"
            FROM operations.tickets t CROSS JOIN docs.documents d CROSS JOIN auth.users u
            WHERE t.ticket_id={ticket} AND d.document_id={document} AND u."Id"={actor}
            """).SingleAsync(token);
        var userFolder = $"{StoragePath.Segment(source.UserName, 65)}_{actor:N}";
        var docFolder = $"{source.OpenedDate}_{StoragePath.Segment(source.Area + "-" + source.Scope, 38)}_" +
            $"{StoragePath.Segment(source.Title, 52)}_T{source.TicketNumber}_D{document:N}";
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.mirror_folder_names VALUES ({actor},{userFolder}) ON CONFLICT (user_id) DO NOTHING;
            INSERT INTO docs.mirror_document_names VALUES ({document},{docFolder}) ON CONFLICT (document_id) DO NOTHING;
            """, token);
        var relativePath = await database.Database.SqlQuery<string>($"""
            SELECT u.folder_name || '/' || d.folder_name AS "Value"
            FROM docs.mirror_folder_names u CROSS JOIN docs.mirror_document_names d
            WHERE u.user_id={actor} AND d.document_id={document}
            """).SingleAsync(token);
        relativePath += $"/v{version:D4}/{StoragePath.Filename(filename)}";
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.share_copies (document_id,version_no,root_id,relative_path)
            VALUES ({document},{version},{root},{relativePath})
            """, token);
    }

    private sealed record PriorIntake(Guid TicketId, Guid DocumentId, int VersionNo, byte[] RequestHash);
    private sealed record FolderSource(string Title, string UserName, long TicketNumber, string OpenedDate,
        string Area, string Scope);
}
