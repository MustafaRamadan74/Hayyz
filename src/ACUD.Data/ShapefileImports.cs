
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Data;

public sealed record ImportTarget(Guid ScopeId, string AuthorityLayerId, string? TargetLayerId, string? LayerKey,
    string? LayerName, string? Stroke, bool InheritReaders, bool ReplaceMatching = false);
public sealed record ShapefileField(string Name, string Type);
public sealed record ShapefileSourceRow(int RowNo, JsonElement Values, string? Geometry, string? Issue);
public sealed record DecodedShapefile(int? SourceSrid, string? Encoding, string GeometryType, bool DroppedDimensions,
    int Total, ShapefileField[] Fields, ShapefileSourceRow[] Rows);
public sealed record ImportSummary(Guid JobId, string Filename, Guid RequestedBy, Guid ScopeId,
    string AuthorityLayerId, string? TargetLayerId, string? LayerKey, string? LayerName, string? Stroke,
    bool InheritReaders, bool ReplaceMatching, string Status, string? SourceCrs, string? Encoding, string? GeometryType,
    bool DroppedDimensions, int? Total, int Revision, bool Configured, JsonElement Fields, JsonElement Mapping,
    string? KeyField, string? LabelField, JsonElement? Errors, Guid? ReviewId, string? PublishedLayerId,
    int Accepted, int Rejected, int Duplicate, int Replacing);
public sealed record ImportPreviewRow(long SourceRow, JsonElement Source, JsonElement? Mapped, JsonElement? Geometry,
    string Status, JsonElement Errors, Guid? MatchedFeatureId);
public sealed record ImportSource(byte[] Content, int Revision);
public sealed record ImportMapping(int Revision, Dictionary<string, string> Mapping, string? KeyField, string? LabelField);

public sealed partial class ShapefileImports(ACUDDbContext db, ParcelReads parcels)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Reserved =
        ["objectid","shape","feature_id","layer_id","ctid","tableoid","xmin","xmax","cmin","cmax","oid"];
    private const string SummaryColumns = """
        j.job_id AS "JobId",j.original_filename AS "Filename",j.requested_by AS "RequestedBy",j.scope_id AS "ScopeId",
        j.authority_layer_id AS "AuthorityLayerId",j.target_layer_id AS "TargetLayerId",j.layer_key AS "LayerKey",
        j.requested_layer_name AS "LayerName",j.stroke AS "Stroke",j.inherit_readers AS "InheritReaders",
        j.replace_matching AS "ReplaceMatching",
        j.status AS "Status",j.source_crs AS "SourceCrs",j.source_encoding AS "Encoding",j.geometry_type AS "GeometryType",
        j.dropped_dimensions AS "DroppedDimensions",j.source_total AS "Total",j.preview_revision AS "Revision",
        j.configured AS "Configured",j.source_fields AS "Fields",j.field_mapping AS "Mapping",j.key_field AS "KeyField",
        j.label_field AS "LabelField",j.error_details AS "Errors",j.publish_request_id AS "ReviewId",j.published_layer_id AS "PublishedLayerId",
        counts.accepted AS "Accepted",counts.rejected AS "Rejected",counts.duplicate AS "Duplicate",counts.replacing AS "Replacing"
        """;
    private const string CountRows = """
        CROSS JOIN LATERAL (SELECT count(*) FILTER (WHERE s.status='ready')::int AS accepted,
            count(*) FILTER (WHERE s.status='rejected')::int AS rejected,
            count(*) FILTER (WHERE s.status='duplicate')::int AS duplicate,
            count(*) FILTER (WHERE s.status='ready' AND s.matched_feature_id IS NOT NULL)::int AS replacing
            FROM imports.staged_features s WHERE s.job_id=j.job_id) counts
        """;

    private const string LegacySummaryColumns = """
        j.job_id AS "JobId",j.original_filename AS "Filename",j.requested_by AS "RequestedBy",j.scope_id AS "ScopeId",
        j.authority_layer_id AS "AuthorityLayerId",j.target_layer_id AS "TargetLayerId",j.layer_key AS "LayerKey",
        j.requested_layer_name AS "LayerName",j.stroke AS "Stroke",j.inherit_readers AS "InheritReaders",
        false AS "ReplaceMatching",
        j.status AS "Status",j.source_crs AS "SourceCrs",j.source_encoding AS "Encoding",j.geometry_type AS "GeometryType",
        j.dropped_dimensions AS "DroppedDimensions",j.source_total AS "Total",j.preview_revision AS "Revision",
        j.configured AS "Configured",j.source_fields AS "Fields",j.field_mapping AS "Mapping",j.key_field AS "KeyField",
        j.label_field AS "LabelField",j.error_details AS "Errors",j.publish_request_id AS "ReviewId",j.published_layer_id AS "PublishedLayerId",
        counts.accepted AS "Accepted",counts.rejected AS "Rejected",counts.duplicate AS "Duplicate",0 AS "Replacing"
        """;
    private const string LegacyCountRows = """
        CROSS JOIN LATERAL (SELECT count(*) FILTER (WHERE s.status='ready')::int AS accepted,
            count(*) FILTER (WHERE s.status='rejected')::int AS rejected,
            count(*) FILTER (WHERE s.status='duplicate')::int AS duplicate
            FROM imports.staged_features s WHERE s.job_id=j.job_id) counts
        """;

    public async Task<ImportSummary?> FindAsync(Guid actor, Guid job, CancellationToken token)
    {
        try
        {
            return await db.Database.SqlQueryRaw<ImportSummary>($$"""
                SELECT {{SummaryColumns}} FROM imports.jobs j {{CountRows}}
                WHERE j.job_id={0} AND j.scope_id IS NOT NULL AND
                  (imports.can_propose({1},j) OR review.request_access(j.publish_request_id,{1}))
                """, job, actor).SingleOrDefaultAsync(token);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedTable)
        {
            return await db.Database.SqlQueryRaw<ImportSummary>($$"""
                SELECT {{LegacySummaryColumns}} FROM imports.jobs j {{LegacyCountRows}}
                WHERE j.job_id={0} AND j.scope_id IS NOT NULL AND
                  (imports.can_propose({1},j) OR review.request_access(j.publish_request_id,{1}))
                """, job, actor).SingleOrDefaultAsync(token);
        }
    }

    public async Task<List<ImportSummary>> ListAsync(Guid actor, int page, CancellationToken token)
    {
        try
        {
            return await db.Database.SqlQueryRaw<ImportSummary>($$"""
                SELECT {{SummaryColumns}} FROM imports.jobs j {{CountRows}}
                WHERE j.scope_id IS NOT NULL AND
                    (imports.can_propose({0},j) OR review.request_access(j.publish_request_id,{0}))
                ORDER BY j.created_at DESC,j.job_id LIMIT 20 OFFSET {1}
                """, actor, (page - 1) * 20).ToListAsync(token);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedTable)
        {
            return await db.Database.SqlQueryRaw<ImportSummary>($$"""
                SELECT {{LegacySummaryColumns}} FROM imports.jobs j {{LegacyCountRows}}
                WHERE j.scope_id IS NOT NULL AND
                    (imports.can_propose({0},j) OR review.request_access(j.publish_request_id,{0}))
                ORDER BY j.created_at DESC,j.job_id LIMIT 20 OFFSET {1}
                """, actor, (page - 1) * 20).ToListAsync(token);
        }
    }

    public async Task<List<ImportPreviewRow>> RowsAsync(Guid actor, Guid job, int page, int size, CancellationToken token)
    {
        try
        {
            return await db.Database.SqlQuery<ImportPreviewRow>($"""
                SELECT s.source_row AS "SourceRow",s.source_values AS "Source",s.mapped_values AS "Mapped",
                    ST_AsGeoJSON(s.shape,12)::jsonb AS "Geometry",s.status AS "Status",s.errors AS "Errors",
                    s.matched_feature_id AS "MatchedFeatureId"
                FROM imports.staged_features s JOIN imports.jobs j USING (job_id)
                WHERE s.job_id={job} AND j.scope_id IS NOT NULL AND
                    (imports.can_propose({actor},j) OR review.request_access(j.publish_request_id,{actor}))
                ORDER BY s.source_row LIMIT {size} OFFSET {(page-1)*size}
                """).ToListAsync(token);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedTable)
        {
            return await db.Database.SqlQuery<ImportPreviewRow>($"""
                SELECT s.source_row AS "SourceRow",s.source_values AS "Source",s.mapped_values AS "Mapped",
                    ST_AsGeoJSON(s.shape,12)::jsonb AS "Geometry",s.status AS "Status",s.errors AS "Errors",
                    NULL::uuid AS "MatchedFeatureId"
                FROM imports.staged_features s JOIN imports.jobs j USING (job_id)
                WHERE s.job_id={job} AND j.scope_id IS NOT NULL AND
                    (imports.can_propose({actor},j) OR review.request_access(j.publish_request_id,{actor}))
                ORDER BY s.source_row LIMIT {size} OFFSET {(page-1)*size}
                """).ToListAsync(token);
        }
    }

    public Task<ImportSource?> SourceAsync(Guid actor, Guid job, CancellationToken token) =>
        db.Database.SqlQuery<ImportSource>($"""
            SELECT source_content AS "Content",preview_revision AS "Revision"
            FROM imports.jobs j WHERE j.job_id={job} AND imports.can_propose({actor},j)
              AND j.status IN ('queued','failed','preview_ready')
            """).SingleOrDefaultAsync(token);

    public async Task<Guid> StartAsync(Guid actor, Guid clientId, string filename, byte[] bytes, ImportTarget target,
        CancellationToken token)
    {
        if (clientId==Guid.Empty || target.ScopeId==Guid.Empty || string.IsNullOrWhiteSpace(target.AuthorityLayerId))
            throw Invalid("Select a layer and scope.");
        if (target.TargetLayerId is { } existing && (existing!=target.AuthorityLayerId || target.LayerKey is not null || target.LayerName is not null))
            throw Invalid("Select either an existing layer or a new layer.");
        if (target.TargetLayerId is null && target.ReplaceMatching)
            throw Invalid("Selective replacement requires choosing an existing target layer.");
        if (target.TargetLayerId is null && (target.LayerKey is not { Length: <=32 } key || !SafeName(key)
            || string.IsNullOrWhiteSpace(target.LayerName) || target.LayerName.Length>100 ||
            target.Stroke is not { } stroke || !Color().IsMatch(stroke)))
            throw Invalid("Supply a new layer title, identifier and six-digit style color.");

        var id = Guid.NewGuid();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO imports.jobs(job_id,requested_by,client_job_id,original_filename,source_content,scope_id,
                authority_layer_id,target_layer_id,requested_layer_name,layer_key,stroke,inherit_readers,replace_matching)
            SELECT {id},{actor},{clientId},{filename},{bytes},{target.ScopeId},{target.AuthorityLayerId},
                {target.TargetLayerId},{target.LayerName},{target.LayerKey},{target.Stroke},{target.InheritReaders},{target.ReplaceMatching}
            WHERE review.can_use({actor},{target.ScopeId},{target.AuthorityLayerId},NULL,'ProposeEdit')
            ON CONFLICT (requested_by,client_job_id) DO NOTHING
            """,token);
        if (inserted==1) return id;

        var hash = SHA256.HashData(bytes);
        var previous = await db.Database.SqlQuery<Guid>($"""
            SELECT j.job_id AS "Value" FROM imports.jobs j WHERE j.client_job_id={clientId}
                AND imports.can_propose({actor},j) AND j.source_sha256={hash} AND j.original_filename={filename}
                AND j.scope_id={target.ScopeId} AND j.authority_layer_id={target.AuthorityLayerId}
                AND j.target_layer_id IS NOT DISTINCT FROM {target.TargetLayerId}::text
                AND j.layer_key IS NOT DISTINCT FROM {target.LayerKey}::text
                AND j.requested_layer_name IS NOT DISTINCT FROM {target.LayerName}::text
                AND j.stroke IS NOT DISTINCT FROM {target.Stroke}::text AND j.inherit_readers={target.InheritReaders}
            """).SingleOrDefaultAsync(token);
        return previous!=Guid.Empty ? previous : throw Forbidden("The scope is unavailable or the upload key is bound to a different upload.");
    }

    public Task<bool> HasProjectionAsync(int srid, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM public.spatial_ref_sys WHERE srid={srid} AND auth_name='EPSG') AS "Value"
            """).SingleAsync(token);

    public async Task StoreDecodeAsync(Guid actor, Guid job, int revision, DecodedShapefile? decoded, string? error,
        CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var status = error is not null ? "failed" : decoded!.Rows.Length == 0 ? "queued" : "preview_ready";
        var errors = error is null ? "[]" : JsonSerializer.Serialize(new[] { error },Json);
        var fields = JsonSerializer.Serialize(decoded?.Fields ?? [],Json);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE imports.jobs j SET status={status},source_crs={decoded?.SourceSrid?.ToString()},
                source_encoding={decoded?.Encoding},geometry_type={decoded?.GeometryType},source_total={decoded?.Total},
                dropped_dimensions={decoded?.DroppedDimensions ?? false},configured=false,
                source_fields={fields}::jsonb,error_details={errors}::jsonb,field_mapping=jsonb_build_object(),
                key_field=NULL,label_field=NULL,preview_revision=preview_revision+1,updated_at=clock_timestamp()
            WHERE job_id={job} AND imports.can_propose({actor},j) AND preview_revision={revision}
                AND status IN ('queued','failed','preview_ready')
            """,token);
        if (updated!=1) throw Conflict("The staging revision changed. Reload the preview.");
        await db.Database.ExecuteSqlAsync($"DELETE FROM imports.staged_features WHERE job_id={job}",token);
        await db.Database.ExecuteSqlAsync($"DELETE FROM imports.proposed_layer_fields WHERE job_id={job}",token);
        if (decoded is { Rows.Length: >0 })
        {
            var rows = JsonSerializer.Serialize(decoded.Rows,Json);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO imports.staged_features(job_id,source_row,source_values,source_shape,shape,source_issue,status,errors)
                SELECT {job},d."rowNo",d."values",p.shape,p.shape,coalesce(d.issue,p.issue),
                    CASE WHEN coalesce(d.issue,p.issue) IS NULL THEN 'ready' ELSE 'rejected' END,
                    CASE WHEN coalesce(d.issue,p.issue) IS NULL THEN '[]'::jsonb ELSE jsonb_build_array(coalesce(d.issue,p.issue)) END
                FROM jsonb_to_recordset({rows}::jsonb) AS d("rowNo" integer,"values" jsonb,geometry text,issue text)
                LEFT JOIN LATERAL imports.try_shape(d.geometry,{decoded.SourceSrid},{decoded.GeometryType}) p ON d.issue IS NULL
                """,token);
        }
        await transaction.CommitAsync(token);
    }

    public async Task ConfigureAsync(Guid actor, Guid job, ImportMapping input, CancellationToken token)
    {
        var plan = await FindAsync(actor,job,token) ?? throw Missing();
        if (plan.RequestedBy!=actor) throw Forbidden("Only the uploader can edit this preview.");
        if (plan.Status!="preview_ready" || plan.Revision!=input.Revision || plan.GeometryType is null)
            throw Conflict("Reload the decoded preview before mapping fields.");
        if (input.Mapping is null || input.Mapping.Count>64 ||
            input.KeyField is { } key && !input.Mapping.ContainsKey(key) ||
            input.LabelField is { } label && !input.Mapping.ContainsKey(label))
            throw Invalid("Select mapped source fields for the feature key and label.");
        if (plan.ReplaceMatching && string.IsNullOrWhiteSpace(input.KeyField))
            throw Invalid("Select a key field (e.g. parcel_number or id) to match existing features for replacement.");

        var fields = plan.Fields.Deserialize<ShapefileField[]>(Json)!.ToDictionary(f=>f.Name,StringComparer.Ordinal);
        var layer = plan.TargetLayerId;
        var declared = plan.GeometryType;
        if (layer is not null)
        {
            var target = (await parcels.LayersAsync(actor,token)).FirstOrDefault(item=>item.LayerId==layer)
                ?? throw Forbidden("The target layer is unavailable.");
            declared = target.GeometryType;
            var targetFields = await parcels.FieldsAsync(actor,layer,token);
            if (input.Mapping.Keys.Any(name=>Reserved.Contains(name.ToLowerInvariant()) || name is
                "geom_Area" or "geom_Length" or "Shape_Area" or "Shape_Length" ||
                !targetFields.Any(field=>field.Name==name && field.Type is not "geometry")))
                throw Invalid("Choose writable fields from the target layer.");
        }
        else if (input.Mapping.Keys.Any(name=>!SafeName(name))) throw Invalid("New fields use lowercase SQL identifiers.");
        if (input.Mapping.Values.Any(name=>name is null || !fields.ContainsKey(name)))
            throw Invalid("One or more source fields are unavailable.");

        var mapping = JsonSerializer.Serialize(input.Mapping,Json);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE imports.jobs j SET field_mapping={mapping}::jsonb,key_field={input.KeyField},label_field={input.LabelField},
                configured=true,preview_revision=preview_revision+1,updated_at=clock_timestamp()
            WHERE job_id={job} AND imports.can_propose({actor},j) AND preview_revision={input.Revision} AND status='preview_ready'
            """,token);
        if (updated!=1) throw Conflict("The staging revision changed. Reload the preview.");
        await db.Database.ExecuteSqlAsync($"DELETE FROM imports.proposed_layer_fields WHERE job_id={job}",token);
        if (layer is null)
        {
            var columns = JsonSerializer.Serialize(input.Mapping.Select((pair,index)=>new
            {
                ordinal=index+1, name=pair.Key, type=fields[pair.Value].Type
            }),Json);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO imports.proposed_layer_fields(job_id,ordinal,field_name,data_type,nullable)
                    SELECT {job},f.ordinal,f.name,f.type,true FROM jsonb_to_recordset({columns}::jsonb)
                    AS f(ordinal integer,name text,type text)
                """,token);
        }
        await ClassifyAsync(job,layer,plan.ScopeId,declared,mapping,input.KeyField,plan.ReplaceMatching,token);
        await transaction.CommitAsync(token);
    }

    // Only classified accepted rows enter a review request. Original rows and counts remain available.
    private Task<int> ClassifyAsync(Guid job, string? layer, Guid scope, string declared, string mapping,
        string? keyField, bool replaceMatching, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            WITH prepared AS MATERIALIZED (
                SELECT s.source_row,p.shape,v.values_json,
                    coalesce(s.source_issue,p.issue,v.issue) AS issue,
                    nullif(lower(btrim(v.values_json->>({keyField}::text))),'') AS key,
                    sha256(ST_AsEWKB(ST_Normalize(p.shape)) || convert_to(v.values_json::text,'UTF8')) AS fingerprint
                FROM imports.staged_features s CROSS JOIN LATERAL (
                    SELECT coalesce(jsonb_object_agg(m.key,s.source_values->m.value),jsonb_build_object()) AS values_json
                    FROM jsonb_each_text({mapping}::jsonb) m
                ) picked CROSS JOIN LATERAL imports.try_values({layer},picked.values_json) v
                CROSS JOIN LATERAL imports.try_shape(ST_AsText(s.source_shape,17),22992,{declared}) p
                WHERE s.job_id={job}
            ), matched AS (
                SELECT p.*,
                    CASE WHEN {replaceMatching} AND {layer}::text IS NOT NULL AND p.key IS NOT NULL THEN (
                        SELECT fr.feature_id
                        FROM catalog.feature_read fr
                        JOIN gis.feature_registry r USING (feature_id)
                        JOIN auth.feature_scopes fs USING (feature_id)
                        WHERE fr.layer_id = {layer} AND fs.scope_id = {scope} AND NOT r.archived
                          AND (
                              lower(btrim(fr.attributes->>({keyField}::text))) = p.key
                              OR fr.feature_id::text = p.key
                              OR fr."OBJECTID"::text = p.key
                          )
                        ORDER BY r.object_id ASC
                        LIMIT 1
                    ) ELSE NULL END AS matched_id
                FROM prepared p
            ), eligible AS (
                SELECT m.source_row,
                    row_number() OVER (PARTITION BY coalesce(m.key,encode(m.fingerprint,'hex')) ORDER BY m.source_row) > 1
                        OR (NOT {replaceMatching} AND imports.row_exists({layer},{scope},{keyField},m.key,m.fingerprint)) AS duplicate
                FROM matched m WHERE m.issue IS NULL AND ({keyField}::text IS NULL OR m.key IS NOT NULL)
            ), results AS (
                SELECT m.*, e.duplicate, coalesce(m.issue,CASE WHEN {keyField}::text IS NOT NULL AND m.key IS NULL
                    THEN 'The matched key is blank.' END) AS rejection
                FROM matched m LEFT JOIN eligible e USING (source_row)
            )
            UPDATE imports.staged_features s SET shape=r.shape,mapped_values=r.values_json,source_key=r.key,row_fingerprint=r.fingerprint,
                matched_feature_id=r.matched_id,
                status=CASE WHEN r.rejection IS NOT NULL THEN 'rejected' WHEN r.duplicate THEN 'duplicate' ELSE 'ready' END,
                errors=CASE WHEN r.rejection IS NOT NULL THEN jsonb_build_array(r.rejection)
                    WHEN r.duplicate THEN jsonb_build_array('Duplicate key or previously imported feature.') ELSE '[]'::jsonb END
            FROM results r WHERE s.job_id={job} AND s.source_row=r.source_row
            """,token);

    public async Task<Guid> SubmitAsync(Guid actor, Guid job, int revision, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var locked = await LockAsync(actor,job,token);
        if (locked.RequestId is Guid existing && locked.Status is "submitted" or "published")
        {
            await transaction.CommitAsync(token);
            return existing;
        }
        if (locked.Status!="preview_ready" || locked.Revision!=revision || !locked.Configured)
            throw Conflict("Save the field mapping and reload the current preview before submission.");
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM imports.staged_features s WHERE s.job_id={job} AND s.status='ready') AS "Value"
            """).SingleAsync(token)) throw Invalid("There are no accepted source rows to submit.");
        if (locked.LayerKey is not null && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM catalog.layers WHERE layer_id={"imp_"+locked.LayerKey}) AS "Value"
            """).SingleAsync(token)) throw Conflict("That layer identifier is already registered.");

        var request = Guid.NewGuid();
        await SetActorAsync(actor,token);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO review.change_requests(request_id,proposer_id,scope_id,supersedes_request_id)
            VALUES ({request},{actor},{locked.ScopeId},
                (SELECT previous.publish_request_id FROM imports.jobs next
                 JOIN imports.jobs previous ON previous.job_id=next.replaces_job_id WHERE next.job_id={job}));
            UPDATE review.change_requests SET status='submitted',submitted_at=clock_timestamp() WHERE request_id={request};
            UPDATE imports.jobs SET status='submitted',publish_request_id={request},updated_at=clock_timestamp() WHERE job_id={job};
            """,token);
        await transaction.CommitAsync(token);
        return request;
    }

    public async Task<Guid> RetryAsync(Guid actor, Guid rejected, Guid clientId, CancellationToken token)
    {
        if (clientId==Guid.Empty) throw Invalid("Supply an upload key.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var locked = await LockAsync(actor,rejected,token);
        if (locked.Status!="rejected") throw Conflict("Only a rejected import can be corrected.");
        var id = Guid.NewGuid();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO imports.jobs(job_id,requested_by,client_job_id,original_filename,source_content,scope_id,authority_layer_id,
                target_layer_id,requested_layer_name,layer_key,stroke,inherit_readers,replace_matching,replaces_job_id)
            SELECT {id},{actor},{clientId},original_filename,source_content,scope_id,authority_layer_id,
                target_layer_id,requested_layer_name,layer_key,stroke,inherit_readers,replace_matching,job_id
            FROM imports.jobs WHERE job_id={rejected} ON CONFLICT (requested_by,client_job_id) DO NOTHING
            """,token);
        if (inserted==0)
        {
            id = await db.Database.SqlQuery<Guid>($"""
                SELECT job_id AS "Value" FROM imports.jobs WHERE requested_by={actor}
                  AND client_job_id={clientId} AND replaces_job_id={rejected}
                """).SingleOrDefaultAsync(token);
            if (id==Guid.Empty) throw Conflict("The upload key is used by another staging job.");
        }
        await transaction.CommitAsync(token);
        return id;
    }

    public async Task PublishAsync(Guid request, Guid actor, string? reason, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(22992,1601)",token);
            await db.Database.SqlQuery<bool>($"SELECT imports.publish({request},{actor},{reason}) AS \"Value\"").SingleAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UniqueViolation or
            PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.DeadlockDetected)
        {
            throw Conflict(error.SqlState==PostgresErrorCodes.UniqueViolation
                ? "The layer identifier or one of the accepted features is already published."
                : "The publication changed. Reload the preview and review decision.");
        }
    }

    private Task<int> SetActorAsync(Guid actor,CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"SELECT set_config('hayyiz.actor_id',{actor.ToString()},true)",token);

    private async Task<LockedImport> LockAsync(Guid actor,Guid job,CancellationToken token) =>
        await db.Database.SqlQuery<LockedImport>($"""
            SELECT j.status AS "Status",j.scope_id AS "ScopeId",j.preview_revision AS "Revision",j.configured AS "Configured",
                j.publish_request_id AS "RequestId",j.layer_key AS "LayerKey"
            FROM imports.jobs j WHERE j.job_id={job} AND imports.can_propose({actor},j) FOR UPDATE
            """).SingleOrDefaultAsync(token) ?? throw Missing();

    private static bool SafeName(string name) => Identifier().IsMatch(name) && !Reserved.Contains(name);
    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$",RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
    [GeneratedRegex("^#[0-9a-fA-F]{6}$",RegexOptions.CultureInvariant)]
    private static partial Regex Color();

    private static ReviewWorkflowException Missing() => new(ReviewFailure.NotFound,"The staging job is unavailable.");
    private static ReviewWorkflowException Invalid(string message) => new(ReviewFailure.Invalid,message);
    private static ReviewWorkflowException Forbidden(string message) => new(ReviewFailure.Forbidden,message);
    private static ReviewWorkflowException Conflict(string message) => new(ReviewFailure.Conflict,message);
    private sealed record LockedImport(string Status, Guid ScopeId, int Revision, bool Configured, Guid? RequestId, string? LayerKey);
}
