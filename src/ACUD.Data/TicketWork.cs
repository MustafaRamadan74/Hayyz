using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public sealed record TicketSummary(Guid TicketId, long TicketNumber, string Title, string Status, string SourceType,
    string LayerId, string CreatedBy, string? AssignedTo, DateTime UpdatedAt, int Revision, bool CanClaim,
    bool CanSubmitDocument, bool CanDecideDocument, Guid? ProposalId, bool CanDiscuss, bool ProposalSourceIsCurrent);
public sealed record TicketSource(Guid DocumentId, int VersionNo, string OriginalFilename, string ContentType,
    string Sha256Hex, int SizeBytes, string UploadedBy, DateTime UploadedAt, string MirrorStatus,
    string? RelativePath, DateTime? LastCheckedAt);
public sealed record TicketEvent(long EventId, string Action, string ActorName, DateTime HappenedAt, string? Reason);
public sealed record TicketDownload(string OriginalFilename, string ContentType, byte[] Content, string? RelativePath);
public sealed record AssignmentSummary(Guid TicketId,long TicketNumber,string LayerId,int Revision,
    string? AssignedTo,JsonElement EligibleEditors);

public sealed class TicketWork(ACUDDbContext database)
{
    public Task<List<TicketSummary>> ListAsync(Guid actor, Guid? ticket, int page, CancellationToken token, bool pendingPlanning = false) =>
        database.Database.SqlQuery<TicketSummary>($"""
            SELECT t.ticket_id AS "TicketId",t.ticket_no AS "TicketNumber",t.title AS "Title",t.status AS "Status",
                t.source_type AS "SourceType",t.layer_id AS "LayerId",creator."UserName" AS "CreatedBy",
                CASE WHEN operations.can_edit_ticket(t.ticket_id,work.assigned_to)
                     THEN assignee."UserName" END AS "AssignedTo",t.updated_at AS "UpdatedAt",t.revision AS "Revision",
                coalesce(work.stage='Edit' AND (work.assigned_to IS NULL OR NOT operations.can_edit_ticket(t.ticket_id,work.assigned_to))
                    AND operations.can_edit_ticket(t.ticket_id,{actor}),false) AS "CanClaim",
                coalesce(work.stage='Edit' AND work.assigned_to={actor} AND t.source_type='feature_document'
                    AND operations.covers(t.ticket_id,{actor},'ProposeEdit'),false) AS "CanSubmitDocument",
                (review.review_id IS NOT NULL AND review.submitted_by<>{actor} AND t.created_by<>{actor}
                    AND operations.covers(t.ticket_id,{actor},'Review') AND review.is_gis_reviewer({actor})) AS "CanDecideDocument",
                proposal.request_id AS "ProposalId",operations.can_discuss(t.ticket_id,{actor}) AS "CanDiscuss",
                NOT EXISTS (SELECT FROM operations.proposal_sources p JOIN docs.documents d USING (document_id)
                    WHERE p.request_id=proposal.request_id AND p.version_no<>d.last_version) AS "ProposalSourceIsCurrent"
            FROM operations.tickets t JOIN auth.users creator ON creator."Id"=t.created_by
            LEFT JOIN operations.tasks work ON work.ticket_id=t.ticket_id AND work.completed_at IS NULL
            LEFT JOIN auth.users assignee ON assignee."Id"=work.assigned_to
            LEFT JOIN operations.document_reviews review ON review.ticket_id=t.ticket_id AND review.decision IS NULL
            LEFT JOIN LATERAL (
                SELECT r.request_id FROM operations.ticket_proposals linked JOIN review.change_requests r USING (request_id)
                WHERE linked.ticket_id=t.ticket_id
                    AND (r.proposer_id={actor} OR operations.covers(t.ticket_id,{actor},'Review'))
                ORDER BY r.created_at DESC,r.request_id LIMIT 1
            ) proposal ON true
            WHERE ({ticket}::uuid IS NULL OR t.ticket_id={ticket}) AND operations.can_open(t.ticket_id,{actor})
                AND (NOT {pendingPlanning} OR (t.source_type='planning' AND t.status='AwaitingReview'
                    AND review.review_id IS NOT NULL AND review.is_gis_reviewer({actor})
                    AND operations.covers(t.ticket_id,{actor},'Review')))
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
                AND operations.version_available(v.document_id,v.version_no)
            ORDER BY v.document_id,v.version_no DESC
            """).ToListAsync(token);

    public Task<List<TicketEvent>> EventsAsync(Guid ticket, Guid actor, CancellationToken token) =>
        database.Database.SqlQuery<TicketEvent>($"""
            SELECT event_id AS "EventId",action AS "Action",actor_name AS "ActorName",happened_at AS "HappenedAt",
                details->>'reason' AS "Reason"
            FROM operations.events WHERE ticket_id={ticket} AND operations.can_open(ticket_id,{actor})
                AND (action NOT IN ('Commented','ClarificationRequested') OR operations.can_discuss(ticket_id,{actor}))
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
                AND operations.version_available(v.document_id,v.version_no)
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
            SELECT CASE WHEN review.is_gis_reviewer({actor})
                THEN operations.decide_document({ticket},{actor},{revision},{accept},{reason}) ELSE false END AS "Value"
            """).SingleAsync(token);

    public Task<List<AssignmentSummary>> AssignmentQueueAsync(Guid actor,int page,CancellationToken token) =>
        database.Database.SqlQuery<AssignmentSummary>($"""
            SELECT t.ticket_id AS "TicketId",t.ticket_no AS "TicketNumber",t.layer_id AS "LayerId",t.revision AS "Revision",
                CASE WHEN operations.can_edit_ticket(t.ticket_id,w.assigned_to) THEN assigned."UserName" END AS "AssignedTo",
                coalesce((
                    SELECT jsonb_agg(jsonb_build_object('id',u."Id",'name',u."UserName") ORDER BY u."UserName",u."Id")
                    FROM (SELECT DISTINCT g.user_id FROM operations.ticket_scopes ts
                        JOIN auth.effective_grants g ON g.scope_id=ts.scope_id AND g.layer_id=t.layer_id
                        WHERE ts.ticket_id=t.ticket_id AND g.action='ClaimTask') eligible
                    JOIN auth.users u ON u."Id"=eligible.user_id
                    WHERE operations.can_edit_ticket(t.ticket_id,u."Id")
                ),'[]'::jsonb) AS "EligibleEditors"
            FROM operations.tickets t JOIN operations.tasks w USING (ticket_id)
            LEFT JOIN auth.users assigned ON assigned."Id"=w.assigned_to
            WHERE w.stage='Edit' AND w.completed_at IS NULL AND operations.covers(t.ticket_id,{actor},'ManageUsers')
            ORDER BY (w.assigned_to IS NOT NULL AND operations.can_edit_ticket(t.ticket_id,w.assigned_to)),t.updated_at,t.ticket_id
            LIMIT 30 OFFSET {(page-1)*30}
            """).ToListAsync(token);

    public Task<bool> AssignAsync(Guid ticket,Guid actor,int revision,Guid? assignee,string reason,CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT operations.assign_task({ticket},{actor},{revision},{assignee},{reason}) AS "Value"
            """).SingleAsync(token);

    public Task<bool> DiscussAsync(Guid ticket,Guid actor,bool clarification,string body,CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT operations.discuss({ticket},{actor},{(clarification ? "ClarificationRequested" : "Commented")},{body}) AS "Value"
            """).SingleAsync(token);
}
