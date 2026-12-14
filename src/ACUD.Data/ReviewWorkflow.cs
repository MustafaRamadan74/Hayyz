using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace ACUD.Data;

public sealed record ReviewDraftItem(
    string LayerId, string Operation, Guid? FeatureId, long? BaseVersion, JsonElement? Attributes,
    string? GeometryWkt, int? Srid, Guid[]? SheetRowIds);

public sealed record ReviewRequestSummary(
    Guid RequestId, Guid ProposerId, Guid ScopeId, string Status, int Revision,
    DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt, Guid? SupersedesRequestId,
    string SubmittedBy, string[] ParcelLabels, string[] Districts, string RequestType,
    string[] ChangedFields, double? AreaDeltaSqM, string? SourceFilename, int? SourceVersion);

public sealed record ReviewRequestDetail(
    Guid RequestId, Guid ProposerId, Guid ScopeId, string Status, int Revision, DateTimeOffset CreatedAt,
    DateTimeOffset? SubmittedAt, Guid? SupersedesRequestId, Guid? ReviewerId, DateTimeOffset? DecidedAt,
    string? DecisionReason, JsonElement Items, JsonElement? SpatialDecision, JsonElement? ImportDecision,
    Guid? TicketId, bool CanUndo, bool CanRedo);
public sealed record ReviewEvidence(JsonElement Documents, JsonElement SheetRows, JsonElement OfficialSources);
public sealed record PendingReviewFeature(Guid RequestId, string LayerId, Guid? FeatureId, string Label, string GeometryEwkbHex);

public enum ReviewFailure { NotFound, Forbidden, Invalid, Conflict }

public sealed class ReviewWorkflowException(ReviewFailure failure, string message) : Exception(message)
{
    public ReviewFailure Failure { get; } = failure;
}

public sealed class ReviewWorkflow(ACUDDbContext db, ReviewPublication publication, ShapefileImports shapefiles)
{
    public Task<List<ReviewRequestSummary>> ListAsync(Guid actor, int page, int pageSize, CancellationToken token,
        string? status = null, bool own = false) =>
        db.Database.SqlQuery<ReviewRequestSummary>($"""
            WITH page AS (
                SELECT r.* FROM review.change_requests r WHERE review.request_access(r.request_id,{actor})
                AND ({status}::text IS NULL OR r.status={status})
                AND (NOT {own} OR r.proposer_id={actor})
                ORDER BY created_at DESC, request_id DESC LIMIT {pageSize} OFFSET {(page - 1) * pageSize}
            )
            SELECT r.request_id AS "RequestId", r.proposer_id AS "ProposerId", r.scope_id AS "ScopeId",
                   r.status AS "Status", r.revision AS "Revision", r.created_at AS "CreatedAt",
                   r.submitted_at AS "SubmittedAt", r.supersedes_request_id AS "SupersedesRequestId",
                   coalesce(u."UserName", r.proposer_id::text) AS "SubmittedBy",
                   coalesce(items.parcel_labels, ARRAY[]::text[]) AS "ParcelLabels",
                   coalesce(items.districts, ARRAY[]::text[]) AS "Districts",
                   coalesce(review.spatial_decision(r.request_id)->>'operation',
                     CASE WHEN imports.comparison(r.request_id) IS NOT NULL THEN 'import'
                          WHEN source.source_type='planning' THEN 'planning'
                          WHEN source.source_type='feature_document' THEN 'document'
                          WHEN items.archives THEN 'archive'
                          WHEN items.creates THEN 'create'
                          WHEN items.has_geometry THEN 'geometry' ELSE 'attributes' END) AS "RequestType",
                   ARRAY(SELECT DISTINCT fields.key FROM review.change_items i
                     JOIN review.base_versions b USING (item_id)
                     CROSS JOIN LATERAL jsonb_object_keys(i.proposed_values) AS fields(key)
                     WHERE i.request_id=r.request_id AND i.operation='update'
                       AND i.proposed_values->fields.key IS DISTINCT FROM b.values_snapshot->fields.key
                     ORDER BY fields.key) AS "ChangedFields",
                   items.area_delta AS "AreaDeltaSqM",
                   source.original_filename AS "SourceFilename", source.version_no AS "SourceVersion"
            FROM page r LEFT JOIN auth.users u ON u."Id"=r.proposer_id
            LEFT JOIN LATERAL (
                SELECT array_agg(DISTINCT info.label) FILTER (WHERE info.label IS NOT NULL) AS parcel_labels,
                       array_agg(DISTINCT info.district) FILTER (WHERE info.district IS NOT NULL) AS districts,
                       bool_or(i.operation='archive') AS archives, bool_or(i.operation='create') AS creates,
                       bool_or(i.proposed_shape IS NOT NULL AND (b.shape_snapshot IS NULL OR NOT ST_Equals(i.proposed_shape,b.shape_snapshot))) AS has_geometry,
                       sum(CASE WHEN i.operation='archive' THEN -ST_Area(b.shape_snapshot)
                                WHEN i.proposed_shape IS NOT NULL
                                THEN ST_Area(i.proposed_shape)-coalesce(ST_Area(b.shape_snapshot),0) END) AS area_delta
                FROM review.change_items i
                LEFT JOIN review.base_versions b USING (item_id)
                LEFT JOIN catalog.feature_read p ON p.feature_id=i.feature_id
                CROSS JOIN LATERAL (SELECT coalesce(nullif(i.proposed_values->>'parcel_number',''),
                    nullif(b.values_snapshot->>'parcel_number',''),p.label,i.proposed_values->>'name') AS label,
                    coalesce(nullif(i.proposed_values->>'district_name',''),nullif(b.values_snapshot->>'district_name',''),p.district) AS district) info
                WHERE i.request_id=r.request_id
            ) items ON true
            LEFT JOIN LATERAL (
                SELECT t.source_type, v.original_filename, v.version_no
                FROM operations.ticket_proposals p JOIN operations.tickets t USING (ticket_id)
                LEFT JOIN operations.proposal_sources s ON s.request_id=p.request_id AND s.ticket_id=p.ticket_id
                LEFT JOIN docs.document_versions v ON v.document_id=s.document_id AND v.version_no=s.version_no
                WHERE p.request_id=r.request_id AND operations.can_open(t.ticket_id,{actor})
                ORDER BY v.version_no DESC NULLS LAST, s.document_id LIMIT 1
            ) source ON true
            ORDER BY r.created_at DESC, r.request_id DESC
            """).ToListAsync(token);

    public Task<int> PendingCountAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM review.change_requests r
            WHERE review.request_access(r.request_id, {actor})
              AND r.status = 'submitted'
              AND review.is_gis_reviewer({actor})
            """).SingleAsync(token);

    public Task<List<PendingReviewFeature>> PendingFeaturesAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<PendingReviewFeature>($"""
            SELECT DISTINCT ON (r.request_id, coalesce(i.feature_id, i.item_id))
                r.request_id AS "RequestId",
                i.layer_id AS "LayerId",
                i.feature_id AS "FeatureId",
                coalesce(
                    nullif(i.proposed_values->>'parcel_number', ''),
                    nullif(i.proposed_values->>'name', ''),
                    p.label,
                    left(coalesce(i.feature_id, i.item_id)::text, 8)
                ) AS "Label",
                encode(ST_AsEWKB(coalesce(i.proposed_shape, p.shape)), 'hex') AS "GeometryEwkbHex"
            FROM review.change_requests r
            JOIN review.change_items i ON i.request_id = r.request_id
            LEFT JOIN catalog.feature_read p ON p.feature_id = i.feature_id
            WHERE review.request_access(r.request_id, {actor})
              AND r.status = 'submitted'
              AND coalesce(i.proposed_shape, p.shape) IS NOT NULL
            ORDER BY r.request_id, coalesce(i.feature_id, i.item_id), r.submitted_at DESC NULLS LAST
            LIMIT 250
            """).ToListAsync(token);

    public Task<ReviewRequestDetail?> ReadAsync(Guid id, Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<ReviewRequestDetail>($"""
            SELECT request_id AS "RequestId", proposer_id AS "ProposerId", scope_id AS "ScopeId",
                   status AS "Status", revision AS "Revision", created_at AS "CreatedAt",
                   submitted_at AS "SubmittedAt", supersedes_request_id AS "SupersedesRequestId",
                   reviewer_id AS "ReviewerId", decided_at AS "DecidedAt", decision_reason AS "DecisionReason",
                   coalesce(imports.review_items(r.request_id),review.item_comparison(r.request_id)) AS "Items",
                   review.spatial_decision(r.request_id) AS "SpatialDecision",
                   imports.comparison(r.request_id) AS "ImportDecision",
                   (SELECT p.ticket_id FROM operations.ticket_proposals p WHERE p.request_id=r.request_id
                       AND operations.can_open(p.ticket_id,{actor})) AS "TicketId",
                   (r.status='draft' AND r.proposer_id={actor} AND EXISTS (
                       SELECT FROM review.draft_cursors c JOIN review.draft_snapshots s USING (request_id,snapshot_id)
                       WHERE c.request_id=r.request_id AND s.parent_id IS NOT NULL
                   )) AS "CanUndo",
                   (r.status='draft' AND r.proposer_id={actor} AND EXISTS (
                       SELECT FROM review.draft_cursors c JOIN review.draft_snapshots s
                           ON s.request_id=c.request_id AND s.parent_id=c.snapshot_id AND NOT s.abandoned
                       WHERE c.request_id=r.request_id
                   )) AS "CanRedo"
            FROM review.change_requests r WHERE r.request_id={id} AND review.request_access(r.request_id,{actor})
            """).SingleOrDefaultAsync(token);

    public Task<ReviewEvidence?> EvidenceAsync(Guid id, Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<ReviewEvidence>($"""
            SELECT coalesce((
                SELECT jsonb_agg(jsonb_build_object('featureId',v.feature_id,'documentId',v.document_id,
                    'title',v.title,'versionNo',v.version_no,'filename',v.original_filename,'contentType',v.content_type)
                    ORDER BY v.feature_id,v.title,v.document_id)
                FROM review.change_items i JOIN docs.feature_document_versions v USING (feature_id)
                JOIN docs.documents d ON d.document_id=v.document_id
                WHERE i.request_id=r.request_id AND v.version_no=d.last_version
                    AND docs.can_open_feature_version(v.feature_id,v.document_id,v.version_no,{actor})
            ),'[]'::jsonb) AS "Documents",
            coalesce((
                SELECT jsonb_agg(jsonb_build_object('sheetRowId',s.sheet_row_id,'sheetName',sheet.name,
                    'sourceRowKey',s.source_row_key,'values',s.values_json) ORDER BY sheet.name,s.source_row_key,s.sheet_row_id)
                FROM records.sheet_rows s JOIN records.sheets sheet USING (sheet_id)
                WHERE s.sheet_row_id IN (
                    SELECT unnest(coalesce(i.proposed_sheet_row_ids,ARRAY[]::uuid[]) || coalesce(b.sheet_row_ids,ARRAY[]::uuid[]) ||
                        review.feature_sheet_ids(i.feature_id))
                    FROM review.change_items i LEFT JOIN review.base_versions b USING (item_id)
                    WHERE i.request_id=r.request_id
                )
            ),'[]'::jsonb) AS "SheetRows",
            coalesce((
                SELECT jsonb_agg(jsonb_build_object('ticketId',s.ticket_id,'documentId',s.document_id,
                    'versionNo',s.version_no,'filename',v.original_filename,'contentType',v.content_type,'sourceIsCurrent',s.version_no=d.last_version)
                    ORDER BY s.document_id,s.version_no)
                FROM operations.proposal_sources s JOIN docs.documents d USING (document_id)
                JOIN docs.document_versions v USING (document_id,version_no)
                WHERE s.request_id=r.request_id AND operations.can_open(s.ticket_id,{actor})
            ),'[]'::jsonb) AS "OfficialSources"
            FROM review.change_requests r WHERE r.request_id={id} AND review.request_access(r.request_id,{actor})
            """).SingleOrDefaultAsync(token);

    public async Task<Guid> CreateAsync(Guid actor, Guid scope, ReviewDraftItem[] items, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var id = await CreateInTransactionAsync(actor, scope, items, token);
        await transaction.CommitAsync(token);
        return id;
    }

    internal async Task<Guid> CreateInTransactionAsync(Guid actor, Guid scope, ReviewDraftItem[] items, CancellationToken token)
    {
        ValidateItems(items);
        await SetActorAsync(actor, token);
        var id = await InsertDraftAsync(actor, scope, null, token);
        await SaveItemsAsync(id, actor, scope, items, token);
        await EnsureHistoryAsync(id, token);
        return id;
    }

    internal async Task<Guid> CreateSpatialDraftAsync(Guid actor, Guid scope, ReviewDraftItem[] items,
        string operation, JsonElement evidence, Guid? supersedes, CancellationToken token)
    {
        ValidateItems(items);
        if (supersedes is Guid previous)
        {
            var rejected = await LockAsync(previous, actor, token);
            if (rejected.ProposerId != actor || rejected.ScopeId != scope)
                throw Forbidden("Only the proposer can correct a rejected request in its original scope.");
            if (rejected.Status != "rejected") throw Conflict("Only rejected requests can be revised.");
        }
        await SetActorAsync(actor, token);
        var id = await InsertDraftAsync(actor, scope, supersedes, token);
        await SaveItemsAsync(id, actor, scope, items, token);
        await WriteSpatialEvidenceAsync(id, operation, evidence, token);
        await EnsureHistoryAsync(id, token);
        return id;
    }

    internal async Task UpdateSpatialDraftAsync(Guid id, Guid actor, Guid scope, int revision,
        ReviewDraftItem[] items, string operation, JsonElement evidence, CancellationToken token)
    {
        ValidateItems(items);
        var request = await LockAsync(id, actor, token);
        CheckEditable(request, actor, revision);
        if (request.ScopeId != scope) throw Conflict("A saved draft must keep its original scope.");
        await SetActorAsync(actor, token);
        await EnsureHistoryAsync(id, token);
        await ReplaceDraftItemsAsync(id, actor, scope, items, token);
        await WriteSpatialEvidenceAsync(id, operation, evidence, token);
        await AdvanceRevisionAsync(id, token);
    }

    private async Task WriteSpatialEvidenceAsync(Guid id, string operation, JsonElement evidence, CancellationToken token)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO review.spatial_edits (request_id,operation,details)
            VALUES ({id},{operation},{evidence.GetRawText()}::jsonb)
            ON CONFLICT (request_id) DO UPDATE SET operation=EXCLUDED.operation, details=EXCLUDED.details
            """, token);
    }

    public async Task SaveAsync(Guid id, Guid actor, int revision, ReviewDraftItem[] items, CancellationToken token)
    {
        ValidateItems(items);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var request = await LockAsync(id, actor, token);
        CheckEditable(request, actor, revision);
        if (await HasSpatialDecisionAsync(id, token))
            throw Conflict("Recalculate this draft through the spatial editing API to preserve its operation and evidence.");
        await SetActorAsync(actor, token);
        await EnsureHistoryAsync(id, token);
        await ReplaceDraftItemsAsync(id, actor, request.ScopeId, items, token);
        await AdvanceRevisionAsync(id, token);
        await transaction.CommitAsync(token);
    }

    private async Task ReplaceDraftItemsAsync(Guid id, Guid actor, Guid scope, ReviewDraftItem[] items,
        CancellationToken token)
    {
        await ClearSnapshotsAsync(id, token);
        await db.Database.ExecuteSqlAsync($"DELETE FROM review.change_items WHERE request_id={id}", token);
        await SaveItemsAsync(id, actor, scope, items, token);
    }

    private Task<int> AdvanceRevisionAsync(Guid id, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"UPDATE review.change_requests SET revision=revision+1 WHERE request_id={id}", token);

    private Task<int> EnsureHistoryAsync(Guid id, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            SELECT review.snapshot_draft({id}) WHERE NOT EXISTS (
                SELECT FROM review.draft_cursors WHERE request_id={id}
            )
            """, token);

    public async Task NavigateDraftAsync(Guid id, Guid actor, int revision, bool redo, CancellationToken token)
    {
        var request = await ReadAsync(id, actor, token) ?? throw Missing();
        if (request.ProposerId != actor) throw Forbidden("Only the draft owner can change its history.");
        if (!await db.Database.SqlQuery<bool>($"""
                SELECT review.navigate_draft({id},{actor},{revision},{redo}) AS "Value"
                """).SingleAsync(token))
            throw Conflict("The history or an approved version changed. Reload the saved draft.");
    }

    public async Task SubmitAsync(Guid id, Guid actor, int revision, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var request = await LockAsync(id, actor, token);
        if (request.ProposerId == actor && request.Status == "submitted" && request.Revision == revision)
        {
            await transaction.CommitAsync(token);
            return;
        }
        CheckEditable(request, actor, revision);
        await db.Database.ExecuteSqlAsync($"""
            SELECT f.feature_id FROM gis.feature_registry f JOIN review.change_items i USING (feature_id)
            WHERE i.request_id={id} ORDER BY f.feature_id FOR UPDATE OF f
            """, token);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM review.change_items i
                LEFT JOIN gis.feature_registry f USING (feature_id)
                WHERE i.request_id={id} AND (
                    (i.feature_id IS NOT NULL AND (f.version IS DISTINCT FROM i.base_version OR f.archived))
                    OR NOT review.can_link_sheets(i.layer_id,{request.ScopeId},i.proposed_sheet_row_ids)
                )
            ) AS "Value"
            """).SingleAsync(token))
            throw Conflict("A feature version or sheet link changed. Review the current values before saving again.");

        await SetActorAsync(actor, token);
        await ClearSnapshotsAsync(id, token);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO review.base_versions (item_id,feature_id,version,values_snapshot,shape_snapshot,sheet_row_ids)
                SELECT i.item_id,i.feature_id,i.base_version,p.attributes,p.shape,review.feature_sheet_ids(i.feature_id)
                FROM review.change_items i JOIN catalog.feature_read p USING (feature_id)
                WHERE i.request_id={id};
            UPDATE review.change_requests SET status='submitted',submitted_at=clock_timestamp() WHERE request_id={id};
            """, token);
        await transaction.CommitAsync(token);
    }

    public async Task ApproveAsync(Guid id, Guid actor, CancellationToken token, string? decisionReason = null)
    {
        if (!await IsReviewerAsync(actor, token)) throw Forbidden("Only a GIS reviewer can decide submissions.");
        var request = await ReadAsync(id, actor, token) ?? throw Missing();
        if (request.ProposerId == actor) throw Forbidden("A proposer cannot approve their own request.");
        if (request.Status == "approved" && request.ReviewerId == actor) return;
        if (request.Status != "submitted") throw Conflict("The request has already been decided or is still a draft.");
        if (request.ImportDecision.HasValue)
        {
            await shapefiles.PublishAsync(id,actor,decisionReason,token);
            return;
        }
        var removal = await db.Database.SqlQuery<string>($"""
            SELECT operations.note_technical_removal({id},{actor},{decisionReason}) AS "Value"
            """).SingleAsync(token);
        if (removal == "Pending") return;
        if (removal is "Rejected" or "Stale")
            throw Conflict("The removal decision rejected this plan or the plan changed.");
        try
        {
            await publication.PublishAsync(id, actor, async (context, target, cancellation) =>
            {
                await context.Database.ExecuteSqlAsync($"SELECT review.apply_feature_changes({target},{actor})", cancellation);
            }, token, decisionReason);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.SerializationFailure
            or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.CheckViolation)
        {
            var current = await ReadAsync(id, actor, token);
            if (current?.Status == "approved" && current.ReviewerId == actor) return;
            throw Conflict("An approved version or the review decision changed. Inspect the current comparison.");
        }
    }

    public async Task RejectAsync(Guid id, Guid actor, string reason, CancellationToken token)
    {
        if (!await IsReviewerAsync(actor, token)) throw Forbidden("Only a GIS reviewer can decide submissions.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var request = await LockAsync(id, actor, token);
        if (request.ProposerId == actor) throw Forbidden("A proposer cannot reject their own request.");
        if (request.Status != "submitted") throw Conflict("Only submitted requests can be rejected.");
        await SetActorAsync(actor, token);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE review.change_requests
            SET status='rejected', reviewer_id={actor}, decided_at=clock_timestamp(), decision_reason={reason}
            WHERE request_id={id}
            """, token);
        await transaction.CommitAsync(token);
    }

    private Task<bool> IsReviewerAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"SELECT review.is_gis_reviewer({actor}) AS \"Value\"").SingleAsync(token);

    public async Task<Guid> ReviseAsync(Guid id, Guid actor, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var request = await LockAsync(id, actor, token);
        if (request.ProposerId != actor) throw Forbidden("Only the original proposer can revise a rejected request.");
        if (request.Status != "rejected") throw Conflict("Only rejected requests can be revised.");
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM imports.jobs WHERE publish_request_id={id} AND scope_id IS NOT NULL) AS "Value"
            """).SingleAsync(token))
            throw Conflict("Open the rejected Shapefile staging job to prepare a correction.");
        if (await HasSpatialDecisionAsync(id, token))
            throw Conflict("Recalculate the geometry and create a linked correction through the spatial editing API.");
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM review.change_items i JOIN gis.feature_registry f USING (feature_id)
                WHERE i.request_id={id} AND f.archived
            ) AS "Value"
            """).SingleAsync(token))
            throw Conflict("A feature in this request has been archived.");

        await SetActorAsync(actor, token);
        var revised = await InsertDraftAsync(actor, request.ScopeId, id, token);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO review.change_items
                (request_id,layer_id,feature_id,base_version,operation,proposed_values,proposed_shape,proposed_sheet_row_ids)
            SELECT {revised},i.layer_id,i.feature_id,f.version,i.operation,i.proposed_values,i.proposed_shape,i.proposed_sheet_row_ids
            FROM review.change_items i LEFT JOIN gis.feature_registry f USING (feature_id)
            WHERE i.request_id={id}
            """, token);
        await EnsureHistoryAsync(revised, token);
        await transaction.CommitAsync(token);
        return revised;
    }

    private Task<int> SetActorAsync(Guid actor, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"SELECT set_config('hayyiz.actor_id',{actor.ToString()},true)", token);

    private Task<bool> HasSpatialDecisionAsync(Guid id, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM review.spatial_edits WHERE request_id={id}) AS "Value"
            """).SingleAsync(token);

    private Task<int> ClearSnapshotsAsync(Guid id, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            DELETE FROM review.base_versions b USING review.change_items i
            WHERE b.item_id=i.item_id AND i.request_id={id}
            """, token);

    private async Task<Guid> InsertDraftAsync(Guid actor, Guid scope, Guid? supersedes, CancellationToken token)
    {
        var id = Guid.NewGuid();
        // Draft creation must validate the selected scope, including the empty UUID case.
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM auth.scopes WHERE scope_id={scope}) AS "Value"
            """).SingleAsync(token))
            throw Forbidden("The requested scope is unavailable.");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO review.change_requests (request_id,scope_id,proposer_id,supersedes_request_id)
            VALUES ({id},{scope},{actor},{supersedes})
            """, token);
        return id;
    }

    private async Task<LockedRequest> LockAsync(Guid id, Guid actor, CancellationToken token) =>
        await db.Database.SqlQuery<LockedRequest>($"""
            SELECT proposer_id AS "ProposerId", scope_id AS "ScopeId", status AS "Status", revision AS "Revision"
            FROM review.change_requests r WHERE r.request_id={id} AND review.request_access(r.request_id,{actor})
            FOR UPDATE OF r
            """).SingleOrDefaultAsync(token) ?? throw Missing();

    private async Task SaveItemsAsync(Guid id, Guid actor, Guid scope, ReviewDraftItem[] items, CancellationToken token)
    {
        foreach (var item in items)
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT review.can_use({actor},{scope},{item.LayerId},{item.FeatureId},'ProposeEdit') AS "Value"
                """).SingleAsync(token))
                throw Forbidden("The request includes a feature outside the permitted layer or scope.");
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT review.can_link_sheets({item.LayerId},{scope},{SheetIds(item)}) AS "Value"
                """).SingleAsync(token))
                throw Invalid("The request includes an unavailable sheet row.");

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO review.change_items
                    (request_id,layer_id,feature_id,base_version,operation,proposed_values,proposed_shape,proposed_sheet_row_ids)
                VALUES ({id},{item.LayerId},{item.FeatureId},{item.BaseVersion},{item.Operation},
                        review.validate_attributes({item.LayerId},{item.Attributes?.GetRawText() ?? "{}"}::jsonb),
                        review.validate_layer_shape({item.LayerId},{item.GeometryWkt}),review.sort_sheet_ids({SheetIds(item)}))
                """, token);
        }
    }

    private static NpgsqlParameter SheetIds(ReviewDraftItem item) =>
        new() { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid, Value = (object?)item.SheetRowIds ?? DBNull.Value };

    private static void CheckEditable(LockedRequest request, Guid actor, int revision)
    {
        if (request.ProposerId != actor) throw Forbidden("Only the proposer can change a draft.");
        if (request.Status != "draft" || request.Revision != revision)
            throw Conflict("The request status or draft revision changed.");
    }

    private static void ValidateItems(ReviewDraftItem[] items)
    {
        if (items is not { Length: >= 1 and <= 50 }) throw Invalid("Supply between 1 and 50 change items.");
        var edited = new HashSet<Guid>();
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.LayerId) || item.LayerId.Length > 80
                || item.Operation is not ("update" or "create" or "archive"))
                throw Invalid("Each item must identify a layer and a supported operation.");
            if (item.Operation == "create" && (item.FeatureId is not null || item.BaseVersion is not null || item.GeometryWkt is null)
                || item.Operation != "create" && (item.FeatureId is null || item.FeatureId == Guid.Empty || item.BaseVersion is null or <= 0))
                throw Invalid("Existing features require a feature ID and base version. New features require geometry.");
            if (item.FeatureId is Guid feature && !edited.Add(feature))
                throw Invalid("A feature can appear only once per request.");
            if (item.Attributes is { ValueKind: not JsonValueKind.Object }
                || item.GeometryWkt is { Length: < 1 or > 500_000 }
                || (item.GeometryWkt is null ? item.Srid is not null : item.Srid != 22992))
                throw Invalid("Use an attribute object and polygon WKT with SRID 22992 when changing geometry.");
            if (item.SheetRowIds is { } rows &&
                (rows.Length > 250 || rows.Contains(Guid.Empty) || rows.Distinct().Count() != rows.Length))
                throw Invalid("Supply up to 250 distinct sheet row IDs.");
            if (item.Operation == "archive" && (item.GeometryWkt is not null || item.SheetRowIds is not null
                || item.Attributes is { } attrs && attrs.EnumerateObject().Any()))
                throw Invalid("An archive item contains only the feature ID and its base version.");
            if (item.Operation == "update" && item.GeometryWkt is null && item.SheetRowIds is null
                && (item.Attributes is not { } patch || !patch.EnumerateObject().Any()))
                throw Invalid("An update item needs at least one proposed change.");
        }
    }

    private static ReviewWorkflowException Missing() => new(ReviewFailure.NotFound, "The request is unavailable.");
    private static ReviewWorkflowException Forbidden(string message) => new(ReviewFailure.Forbidden, message);
    private static ReviewWorkflowException Invalid(string message) => new(ReviewFailure.Invalid, message);
    private static ReviewWorkflowException Conflict(string message) => new(ReviewFailure.Conflict, message);

    private sealed record LockedRequest(Guid ProposerId, Guid ScopeId, string Status, int Revision);
}
