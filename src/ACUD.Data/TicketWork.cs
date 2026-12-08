using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public sealed record TicketSummary(Guid TicketId, long TicketNumber, string Title, string Status, string SourceType,
    string LayerId, string CreatedBy, string? AssignedTo, DateTime UpdatedAt, int Revision, bool CanClaim,
    bool CanSubmitDocument, bool CanDecideDocument, Guid? ProposalId);
public sealed record TicketSource(Guid DocumentId, int VersionNo, string OriginalFilename, string ContentType,
    string Sha256Hex, int SizeBytes, string UploadedBy, DateTime UploadedAt, string MirrorStatus,
    string? RelativePath, DateTime? LastCheckedAt);
public sealed record TicketEvent(long EventId, string Action, string ActorName, DateTime HappenedAt, string? Reason);
public sealed record TicketDownload(string OriginalFilename, string ContentType, byte[] Content, string? RelativePath);

public sealed class TicketWork(ACUDDbContext database)
{
    public Task<List<TicketSummary>> ListAsync(Guid actor, Guid? ticket, int page, CancellationToken token) =>
        database.Database.SqlQuery<TicketSummary>($"""
            SELECT t.ticket_id AS "TicketId",t.ticket_no AS "TicketNumber",t.title AS "Title",t.status AS "Status",
                t.source_type AS "SourceType",t.layer_id AS "LayerId",creator."UserName" AS "CreatedBy",
                CASE WHEN operations.can_open(t.ticket_id,work.assigned_to)
                      AND operations.covers(t.ticket_id,work.assigned_to,'ClaimTask')
                     THEN assignee."UserName" END AS "AssignedTo",t.updated_at AS "UpdatedAt",t.revision AS "Revision",
                coalesce(work.stage='Edit' AND (work.assigned_to IS NULL OR NOT operations.can_open(t.ticket_id,work.assigned_to)
                    OR NOT operations.covers(t.ticket_id,work.assigned_to,'ClaimTask'))
                    AND operations.covers(t.ticket_id,{actor},'ClaimTask'),false) AS "CanClaim",
                coalesce(work.stage='Edit' AND work.assigned_to={actor} AND t.source_type='feature_document'
                    AND operations.covers(t.ticket_id,{actor},'ProposeEdit'),false) AS "CanSubmitDocument",
                (review.review_id IS NOT NULL AND review.submitted_by<>{actor} AND t.created_by<>{actor}
                    AND operations.covers(t.ticket_id,{actor},'Review')) AS "CanDecideDocument",
                proposal.request_id AS "ProposalId"
            FROM operations.tickets t JOIN auth.users creator ON creator."Id"=t.created_by
            LEFT JOIN operations.tasks work ON work.ticket_id=t.ticket_id AND work.completed_at IS NULL
            LEFT JOIN auth.users assignee ON assignee."Id"=work.assigned_to
            LEFT JOIN operations.document_reviews review ON review.ticket_id=t.ticket_id AND review.decision IS NULL
            LEFT JOIN LATERAL (
                SELECT r.request_id FROM operations.ticket_proposals linked JOIN review.change_requests r USING (request_id)
                WHERE linked.ticket_id=t.ticket_id ORDER BY r.created_at DESC,r.request_id LIMIT 1
            ) proposal ON true
            WHERE ({ticket}::uuid IS NULL OR t.ticket_id={ticket}) AND operations.can_open(t.ticket_id,{actor})
            ORDER BY t.updated_at DESC,t.ticket_id LIMIT 30 OFFSET {(page - 1) * 30}
            """).ToListAsync(token);

    public Task<List<TicketSource>> SourcesAsync(Guid ticket, Guid actor, CancellationToken token) =>
        database.Database.SqlQuery<TicketSource>($"""
            SELECT v.document_id AS "DocumentId",v.version_no AS "VersionNo",
              v.original_filename AS "OriginalFilename",v.content_type AS "ContentType",encode(v.sha256,'hex') AS "Sha256Hex",
              v.size_bytes AS "SizeBytes",COALESCE(upload.actor_name,u."UserName") AS "UploadedBy",
              v.uploaded_at AS "UploadedAt",COALESCE(copy.status,'NeedsAttention') AS "MirrorStatus",
              copy.relative_path AS "RelativePath",copy.last_checked_at AS "LastCheckedAt"
            FROM operations.ticket_sources s JOIN docs.document_versions v USING (document_id,version_no)
            JOIN auth.users u ON u."Id"=v.uploaded_by
            LEFT JOIN operations.intake_requests receipt
                ON receipt.actor_id=v.uploaded_by AND receipt.upload_key=v.upload_key
            LEFT JOIN operations.events upload ON upload.ticket_id=s.ticket_id AND upload.operation_id=receipt.upload_key
                AND upload.action='SourceUploaded' AND upload.actor_id=v.uploaded_by
            LEFT JOIN LATERAL (
                SELECT relative_path,status,last_checked_at FROM docs.share_copies
                WHERE document_id=v.document_id AND version_no=v.version_no ORDER BY root_id LIMIT 1
            ) copy ON true
            WHERE s.ticket_id={ticket} AND operations.can_open(s.ticket_id,{actor})
            ORDER BY v.document_id,v.version_no DESC
            """).ToListAsync(token);

    public Task<List<TicketEvent>> EventsAsync(Guid ticket, Guid actor, CancellationToken token) =>
        database.Database.SqlQuery<TicketEvent>($"""
            SELECT event_id AS "EventId",action AS "Action",actor_name AS "ActorName",happened_at AS "HappenedAt",
                details->>'reason' AS "Reason"
            FROM operations.events WHERE ticket_id={ticket} AND operations.can_open(ticket_id,{actor})
            ORDER BY event_id DESC LIMIT 100
            """).ToListAsync(token);

    public Task<TicketDownload?> DownloadAsync(Guid ticket, Guid document, int version, Guid actor,
        CancellationToken token) =>
        database.Database.SqlQuery<TicketDownload>($"""
            SELECT v.original_filename AS "OriginalFilename",v.content_type AS "ContentType",v.content AS "Content",
                copy.relative_path AS "RelativePath"
            FROM operations.ticket_sources s JOIN docs.document_versions v USING (document_id,version_no)
            LEFT JOIN LATERAL (
                SELECT relative_path FROM docs.share_copies
                WHERE document_id=v.document_id AND version_no=v.version_no ORDER BY root_id LIMIT 1
            ) copy ON true
            WHERE s.ticket_id={ticket} AND s.document_id={document} AND s.version_no={version}
                AND operations.can_open(s.ticket_id,{actor})
            """).SingleOrDefaultAsync(token);

    public async Task<bool> ClaimAsync(Guid ticket, Guid actor, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var claimed = await database.Database.SqlQuery<bool>($"""
            SELECT operations.claim_task({ticket},{actor}) AS "Value"
            """).SingleAsync(token);
        if (claimed) await transaction.CommitAsync(token);
        return claimed;
    }

    public Task<bool> SubmitDocumentAsync(Guid ticket, Guid actor, int revision, Guid document, int version,
        string reason, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT operations.submit_document({ticket},{actor},{revision},{document},{version},{reason}) AS "Value"
            """).SingleAsync(token);

    public Task<bool> DecideDocumentAsync(Guid ticket, Guid actor, int revision, bool accept, string? reason,
        CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT operations.decide_document({ticket},{actor},{revision},{accept},{reason}) AS "Value"
            """).SingleAsync(token);
}
