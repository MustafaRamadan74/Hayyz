using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Hayyiz.Data;

public sealed record StagedSheetInput(int row_no, string? match_value, IReadOnlyDictionary<string, string?> values_json);
public sealed record SheetImport(Guid ImportId, string Filename, string? Worksheet, string SourceKey, string CandidateField, int Total);
public sealed record StagedSheetRow(int RowNo, string? MatchValue, JsonElement Values, int CandidateCount, JsonElement Candidates);

public sealed class SheetStaging(HayyizDbContext db, ReviewWorkflow review)
{
    public Task<List<SheetImport>> ListAsync(Guid actor, int page, CancellationToken token) =>
        db.Database.SqlQuery<SheetImport>($"""
            SELECT j.import_id AS "ImportId",j.filename AS "Filename",j.worksheet AS "Worksheet",
                   j.source_key AS "SourceKey",j.candidate_field AS "CandidateField",j.row_count AS "Total"
            FROM records.sheet_imports j WHERE j.imported_by={actor}
                AND review.can_use({actor},j.scope_id,j.layer_id,NULL,'ProposeEdit')
            ORDER BY j.created_at DESC,j.import_id LIMIT 25 OFFSET {(page-1)*25}
            """).ToListAsync(token);

    public async Task<Guid> ProposeAsync(Guid actor, Guid import, int rowNo, Guid feature, long version, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var match = await db.Database.SqlQuery<LinkMatch>($"""
            SELECT layer_id AS "LayerId", scope_id AS "ScopeId", approved_version AS "Version",
                   existing_rows AS "ExistingRows", selected_row AS "SelectedRow"
            FROM review.stage_sheet_link({actor},{import},{rowNo},{feature})
            """).SingleOrDefaultAsync(token)
            ?? throw new ReviewWorkflowException(ReviewFailure.NotFound, "The staged row or selected match is unavailable.");
        if (match.Version != version)
            throw new ReviewWorkflowException(ReviewFailure.Conflict, "The matched feature changed. Reload the candidate before proposing the link.");
        if (match.ExistingRows.Contains(match.SelectedRow))
            throw new ReviewWorkflowException(ReviewFailure.Conflict, "The selected row is already linked to this feature.");
        var items = new ReviewDraftItem[] { new(match.LayerId,"update",feature,version,null,null,null,
            [.. match.ExistingRows,match.SelectedRow]) };
        var requestId = await review.CreateInTransactionAsync(actor, match.ScopeId, items, token);
        await transaction.CommitAsync(token);
        return requestId;
    }

    private sealed record LinkMatch(string LayerId, Guid ScopeId, long Version, Guid[] ExistingRows, Guid SelectedRow);
    public async Task<Guid> SaveAsync(Guid actor, string layer, Guid scope, string filename, string? worksheet,
        string sourceKey, string candidateField, List<StagedSheetInput> rows, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(rows);
        var inserted = await db.Database.ExecuteSqlAsync($"""
            WITH batch AS (
                INSERT INTO records.sheet_imports
                    (import_id,imported_by,layer_id,scope_id,filename,worksheet,source_key,candidate_field,row_count)
                SELECT {id},{actor},{layer},{scope},{filename},{worksheet},{sourceKey},{candidateField},{rows.Count}
                WHERE (SELECT count(*) FROM auth.effective_grants WHERE
                    user_id={actor} AND layer_id={layer} AND scope_id={scope} AND action IN ('View','ProposeEdit'))=2
                RETURNING import_id
            )
            INSERT INTO records.staged_sheet_rows (import_id,row_no,match_value,values_json)
            SELECT batch.import_id,input.row_no,input.match_value,input.values_json
            FROM batch CROSS JOIN jsonb_to_recordset({payload}::jsonb)
                AS input(row_no integer,match_value text,values_json jsonb)
            """, token);
        return inserted == rows.Count ? id : Guid.Empty;
    }

    public Task<SheetImport?> FindAsync(Guid actor, Guid id, CancellationToken token) =>
        db.Database.SqlQuery<SheetImport>($"""
            SELECT j.import_id AS "ImportId",j.filename AS "Filename",j.worksheet AS "Worksheet",
                   j.source_key AS "SourceKey",j.candidate_field AS "CandidateField",j.row_count AS "Total"
            FROM records.sheet_imports j WHERE j.import_id={id} AND j.imported_by={actor}
            AND (SELECT count(*) FROM auth.effective_grants g
                WHERE g.user_id={actor} AND g.layer_id=j.layer_id AND g.scope_id=j.scope_id AND g.action IN ('View','ProposeEdit'))=2
            """).SingleOrDefaultAsync(token);

    public Task<List<StagedSheetRow>> PreviewAsync(Guid actor, Guid id, int page, int size, CancellationToken token,
        int? rowNo = null, int matchesPage = 1) =>
        db.Database.SqlQuery<StagedSheetRow>($"""
            WITH wanted AS (
                SELECT row.row_no,row.match_value,row.values_json,j.layer_id,j.scope_id,j.candidate_field
                FROM records.staged_sheet_rows row JOIN records.sheet_imports j USING (import_id)
                WHERE row.import_id={id} AND j.imported_by={actor} AND ({rowNo}::integer IS NULL OR row.row_no={rowNo}) AND (
                    SELECT count(*) FROM auth.effective_grants g WHERE g.user_id={actor}
                    AND g.layer_id=j.layer_id AND g.scope_id=j.scope_id AND g.action IN ('View','ProposeEdit'))=2
                ORDER BY row.row_no LIMIT {size} OFFSET {(page-1)*size}
            )
            SELECT w.row_no AS "RowNo",w.match_value AS "MatchValue",w.values_json AS "Values",
                   (c.total)::integer AS "CandidateCount",coalesce(c.items,'[]'::jsonb) AS "Candidates"
            FROM wanted w LEFT JOIN LATERAL (
                SELECT coalesce(max(hits.total),0) AS total,
                    jsonb_agg(jsonb_build_object('featureId',hits.feature_id,'label',hits.label,'district',hits.district,'version',hits.version)
                        ORDER BY hits.feature_id) AS items
                FROM (
                    SELECT f.feature_id,f.label,f.district,r.version,count(*) OVER () AS total
                    FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
                    JOIN auth.feature_scopes scope ON scope.feature_id=f.feature_id AND scope.scope_id=w.scope_id
                    WHERE f.layer_id=w.layer_id AND NOT r.archived AND w.match_value IS NOT NULL
                      AND btrim(f.attributes->>w.candidate_field)=w.match_value
                      AND EXISTS (SELECT FROM auth.effective_grants g WHERE g.user_id={actor}
                          AND g.layer_id=w.layer_id AND g.scope_id=w.scope_id AND g.action='View')
                    ORDER BY f.feature_id LIMIT 20 OFFSET {(matchesPage-1)*20}
                ) hits
            ) c ON true ORDER BY w.row_no
            """).ToListAsync(token);
}
