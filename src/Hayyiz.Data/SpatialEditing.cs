using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Hayyiz.Data;

public sealed record SpatialSourceSelection(Guid FeatureId, long BaseVersion);
public sealed record SpatialPoint(double X, double Y);
public sealed record SpatialReferenceSnap(Guid ReferenceFeatureId, string Mode, double? ToleranceMetres);
public sealed record SpatialVertexEdit(int Part, int Ring, int Index, string Action, double? X, double? Y,
    SpatialReferenceSnap? SnapTo);
public sealed record SpatialSnapRequest(Guid ScopeId, Guid ReferenceFeatureId, int Srid, string Mode,
    double X, double Y, double? ToleranceMetres);
public sealed record SpatialSnap(Guid ReferenceFeatureId, long ReferenceVersion, string Mode, SpatialPoint Source,
    SpatialPoint? Target, double DistanceMetres, double ToleranceMetres);

public sealed record SpatialCommand(
    string LayerId, Guid ScopeId, int Srid, string Operation, SpatialSourceSelection[]? Sources,
    string? GeometryWkt, string? ToolWkt, int? Part, string? PathToReplace, double? ToleranceMetres,
    double? DeltaX, double? DeltaY, double? AngleDegrees, double? PivotX, double? PivotY, SpatialVertexEdit? Vertex,
    string? CoverageWkt, JsonElement? Attributes, JsonElement[]? ResultAttributes, Guid[][]? ResultSheetRowIds,
    Guid? SupersedesRequestId);

public sealed record SpatialResult(int Position, Guid? FeatureId, string? SuggestedBusinessId, string? GeometryWkt,
    string? GeometryEwkbHex, JsonElement? Geometry, double AreaSquareMetres, double LengthMetres, int HoleCount,
    JsonElement Attributes);

public sealed record SpatialPreview(string Operation, int Srid, double CoordinateResolutionMetres,
    double BeforeAreaSquareMetres, double AfterAreaSquareMetres, double AddedAreaSquareMetres, double RemovedAreaSquareMetres,
    SpatialResult[] Results, JsonElement[] Snaps, JsonElement[] Messages, string[] AttributeConflicts, bool CanCreateDraft);

public sealed class SpatialEditing(HayyizDbContext db, ReviewWorkflow review)
{
    private const double DefaultTolerance = 0.001;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<SpatialPreview> PreviewAsync(SpatialCommand command, Guid actor, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var plan = await BuildAsync(command, actor, token);
        await transaction.CommitAsync(token);
        return plan.Preview;
    }

    public async Task<Guid> DraftAsync(SpatialCommand command, Guid actor, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var plan = await BuildAsync(command, actor, token);
        var preview = plan.Preview;
        if (!preview.CanCreateDraft)
            throw Invalid("Confirm distinct split identifiers or resolve the merge attribute conflicts before creating the draft.");

        var evidence = JsonSerializer.SerializeToElement(new
        {
            preview.Srid, preview.CoordinateResolutionMetres, preview.BeforeAreaSquareMetres, preview.AfterAreaSquareMetres,
            preview.AddedAreaSquareMetres, preview.RemovedAreaSquareMetres, preview.Messages, preview.Snaps,
            command.CoverageWkt,
            sources = command.Sources,
            results = preview.Results.Select((result, index) => new
            {
                result.Position, result.FeatureId, result.SuggestedBusinessId, result.AreaSquareMetres,
                sheetRowIds = command.ResultSheetRowIds?[index]
            })
        }, Json);
        var id = await review.CreateSpatialDraftAsync(actor, command.ScopeId, plan.Items, command.Operation,
            evidence, command.SupersedesRequestId, token);
        await transaction.CommitAsync(token);
        return id;
    }

    public async Task<SpatialSnap> SnapAsync(SpatialSnapRequest request, Guid actor, CancellationToken token)
    {
        var tolerance = request.ToleranceMetres ?? DefaultTolerance;
        if (!ValidCoordinate(request.X) || !ValidCoordinate(request.Y) || !ValidTolerance(tolerance)
            || request.Mode is not ("vertex" or "edge"))
            throw Invalid("Supply a finite point, a positive tolerance and vertex or edge snapping mode.");

        var raw = await db.Database.SqlQuery<JsonElement>($"""
            SELECT spatial.snap_geometry(p.shape,ST_SetSRID(ST_MakePoint({request.X},{request.Y}),{request.Srid}),
                       {request.Mode},{tolerance}) ||
                   jsonb_build_object('referenceFeatureId',p.feature_id,'referenceVersion',f.version) AS "Value"
            FROM catalog.feature_read p JOIN gis.feature_registry f USING (feature_id)
            JOIN catalog.layers l ON l.layer_id=f.layer_id
            WHERE p.feature_id={request.ReferenceFeatureId} AND NOT f.archived AND l.srid={request.Srid}
              AND p.shape IS NOT NULL AND NOT ST_IsEmpty(p.shape) AND ST_IsValid(p.shape)
              AND review.can_use({actor},{request.ScopeId},f.layer_id,p.feature_id,'View')
            """).ToListAsync(token);
        if (raw.Count == 0) throw Missing("The reference feature is unavailable in this scope and CRS.");
        return raw[0].Deserialize<SpatialSnap>(Json)!;
    }

    private async Task<SpatialPlan> BuildAsync(SpatialCommand command, Guid actor, CancellationToken token)
    {
        var selections = command.Sources ?? [];
        Validate(command, selections);
        var layer = await db.Database.SqlQuery<SpatialLayer>($"""
            SELECT geometry_type AS "GeometryType",srid AS "Srid",spatial.family(geometry_type) AS "Family"
            FROM catalog.layers WHERE layer_id={command.LayerId}
                AND review.can_use({actor},{command.ScopeId},layer_id,NULL,'ProposeEdit')
            """).SingleOrDefaultAsync(token)
            ?? throw new ReviewWorkflowException(ReviewFailure.Forbidden, "The layer is unavailable for editing in this scope.");
        if (layer.Srid != command.Srid || layer.Srid != 22992 || layer.Family is null)
            throw Invalid("Supply the registered geometry type in the layer CRS (EPSG:22992).");
        if (layer.Family != "polygon" && command.Operation is "split" or "merge" or "reshape" or "vertices" or "multipart" or "holes")
            throw Invalid("This editing operation requires a polygon layer.");

        var ids = selections.Select(selection => selection.FeatureId).ToArray();
        var sources = await db.Database.SqlQuery<SpatialSource>($"""
            SELECT p.feature_id AS "FeatureId",f.version AS "Version",p.label AS "Label",p.attributes AS "Attributes",
                   CASE WHEN NOT ST_IsEmpty(p.shape) THEN ST_AsText(p.shape,17) END AS "Wkt",coalesce(ST_Area(p.shape),0) AS "Area"
            FROM catalog.feature_read p JOIN gis.feature_registry f USING (feature_id)
            WHERE p.feature_id=ANY({ids}) AND f.layer_id={command.LayerId} AND NOT f.archived
              AND review.can_use({actor},{command.ScopeId},f.layer_id,p.feature_id,'ProposeEdit')
            ORDER BY array_position({ids},p.feature_id)
            """).ToListAsync(token);
        if (sources.Count != selections.Length)
            throw Missing("One or more source features are unavailable in this scope.");
        if (selections.Where((selection, index) => selection.BaseVersion != sources[index].Version).Any())
            throw new ReviewWorkflowException(ReviewFailure.Conflict, "A source version changed. Reload the approved feature before previewing.");

        SpatialSnap? vertexSnap = null;
        var sketch = command;
        if (command.Vertex is { SnapTo: { } snap } v)
        {
            vertexSnap = await SnapAsync(new SpatialSnapRequest(command.ScopeId,snap.ReferenceFeatureId,command.Srid,
                snap.Mode,v.X!.Value,v.Y!.Value,snap.ToleranceMetres), actor, token);
            if (vertexSnap.Target is { } target)
                sketch = command with { Vertex = v with { X = target.X, Y = target.Y } };
        }

        var data = JsonSerializer.Serialize(sketch, Json);
        var wkts = sources.Select(item => item.Wkt).ToArray();
        var shapes = await db.Database.SqlQuery<ProposedShape>($"""
            SELECT p.result_no AS "Position",ST_AsText(p.shape,17) AS "Wkt",encode(ST_AsEWKB(p.shape),'hex') AS "EwkbHex",
                   ST_AsGeoJSON(p.shape,17)::jsonb AS "Geometry",coalesce(ST_Area(p.shape),0) AS "Area",
                   coalesce(CASE WHEN {layer.Family}='polygon' THEN ST_Perimeter(p.shape) ELSE ST_Length(p.shape) END,0) AS "Length",
                   (SELECT coalesce(sum(ST_NumInteriorRings(d.geom)),0)::integer
                    FROM ST_Dump(ST_CollectionExtract(p.shape,3)) d) AS "Holes",p.snaps AS "Snaps"
            FROM spatial.propose({command.Operation},{layer.GeometryType},{layer.Srid},{wkts},{data}::jsonb) p
            ORDER BY p.result_no
            """).ToListAsync(token);
        if ((command.ResultAttributes is { } attrs && attrs.Length != shapes.Count)
            || (command.ResultSheetRowIds is { } links && links.Length != shapes.Count))
            throw Invalid("Supply one set of result attributes and sheet rows per proposed geometry.");

        var topology = command.Operation is "split" or "merge";
        var creates = topology || command.Operation == "draw";
        var common = creates ? CommonAttributes(sources, command.Operation) : [];
        var overrides = Values(command.Attributes);
        var unresolved = command.Operation == "merge"
            ? Conflicts(sources).Where(key => !overrides.ContainsKey(key)
                && !(command.ResultAttributes is { Length: 1 } extra && extra[0].TryGetProperty(key,out _))).ToArray()
            : [];
        var results = new List<SpatialResult>();
        var items = new List<ReviewDraftItem>();
        var businessIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var splitKey = command.Operation == "split" ? BusinessKey(sources[0].Attributes) : null;
        if (topology)
            items.AddRange(sources.Select(source => new ReviewDraftItem(command.LayerId,"archive",source.FeatureId,
                source.Version,null,null,null,null)));

        for (var index = 0; index < shapes.Count; index++)
        {
            var shape = shapes[index];
            var original = sources.FirstOrDefault();
            var patch = new Dictionary<string, JsonElement>(common);
            string? suggestion = null;
            if (command.Operation == "split")
                suggestion = $"{original!.Label ?? "Parcel"}-{index + 1}";
            foreach (var pair in overrides) patch[pair.Key] = pair.Value;
            if (command.ResultAttributes is { } patches)
                foreach (var pair in patches[index].EnumerateObject()) patch[pair.Name] = pair.Value;

            var patchJson = JsonSerializer.Serialize(patch, Json);
            var updated = await db.Database.SqlQuery<JsonElement>($"""
                SELECT review.validate_attributes({command.LayerId},{patchJson}::jsonb) AS "Value"
                """).SingleAsync(token);
            if (splitKey is not null && updated.TryGetProperty(splitKey,out var businessId)
                && businessId.ValueKind == JsonValueKind.String && businessId.GetString()?.Trim() is { Length: > 0 } chosen)
                businessIds.Add(chosen);
            // Retain approved fields when reporting edits. The change item itself contains only the writable patch.
            var displayed = creates ? Values(updated) : Values(original!.Attributes);
            foreach (var pair in updated.EnumerateObject()) displayed[pair.Name] = pair.Value;
            var wkt = command.Operation == "attributes" ? null : shape.Wkt;
            results.Add(new SpatialResult(shape.Position,creates ? null : original!.FeatureId,suggestion,
                shape.Wkt,shape.EwkbHex,shape.Geometry,shape.Area,shape.Length,shape.Holes,JsonSerializer.SerializeToElement(displayed,Json)));
            items.Add(new ReviewDraftItem(command.LayerId,creates ? "create" : "update",
                creates ? null : original!.FeatureId,creates ? null : original!.Version,updated,wkt,
                wkt is null ? null : command.Srid,command.ResultSheetRowIds?[index]));
        }

        var resultWkts = shapes.Select(shape => shape.Wkt).ToArray();
        var quality = layer.Family == "polygon" ? await db.Database.SqlQuery<JsonElement>($"""
            SELECT spatial.quality({command.LayerId},{command.ScopeId},{actor},{ids},{resultWkts},{layer.Srid},{command.CoverageWkt}) AS "Value"
            """).SingleAsync(token) : JsonSerializer.SerializeToElement(Array.Empty<JsonElement>());
        var area = await AreaDifferenceAsync(wkts,resultWkts,layer.Srid,token);
        var snaps = shapes[0].Snaps.EnumerateArray().ToList();
        if (vertexSnap is not null) snaps.Add(JsonSerializer.SerializeToElement(vertexSnap,Json));
        var messages = quality.EnumerateArray().ToList();
        var needsIdentifiers = splitKey is not null && businessIds.Count != shapes.Count;
        if (needsIdentifiers)
            messages.Add(JsonSerializer.SerializeToElement(new
            {
                code = "splitIdentifiers", severity = "error", message = "Confirm a distinct business identifier for each part."
            }, Json));
        return new SpatialPlan(new SpatialPreview(command.Operation,layer.Srid,0.0001,
            sources.Sum(source => source.Area),shapes.Sum(result => result.Area),area.Added,area.Removed,
            results.ToArray(),snaps.ToArray(),messages.ToArray(),unresolved,unresolved.Length == 0 && !needsIdentifiers),items.ToArray());
    }

    private Task<AreaDifference> AreaDifferenceAsync(string?[] sources, string?[] proposed, int srid, CancellationToken token) =>
        db.Database.SqlQuery<AreaDifference>($"""
            WITH shapes AS (
                SELECT coalesce((SELECT ST_UnaryUnion(ST_Collect(ST_GeomFromText(wkt,{srid})))
                    FROM unnest({sources}) AS b(wkt)),ST_GeomFromText('POLYGON EMPTY',{srid})) AS before,
                    coalesce((SELECT ST_UnaryUnion(ST_Collect(ST_GeomFromText(wkt,{srid})))
                    FROM unnest({proposed}) AS a(wkt)),ST_GeomFromText('POLYGON EMPTY',{srid})) AS proposed
            )
            SELECT ST_Area(ST_Difference(proposed,before)) AS "Added", ST_Area(ST_Difference(before,proposed)) AS "Removed"
            FROM shapes
            """).SingleAsync(token);

    private static Dictionary<string, JsonElement> Values(JsonElement? json) =>
        json?.EnumerateObject().ToDictionary(pair => pair.Name,pair => pair.Value,StringComparer.Ordinal) ?? [];

    private static string? BusinessKey(JsonElement attributes) =>
        attributes.TryGetProperty("parcel_number",out _) ? "parcel_number"
            : attributes.TryGetProperty("name",out _) ? "name" : null;

    private static Dictionary<string, JsonElement> Copyable(SpatialSource source)
    {
        var values = Values(source.Attributes);
        foreach (var key in new[] { "OBJECTID", "id", "ID_sheets", "geom_Area", "geom_Length", "Shape_Area", "Shape_Length" })
            values.Remove(key);
        return values;
    }

    private static string[] Conflicts(List<SpatialSource> sources)
    {
        var values = sources.Select(Copyable).ToArray();
        return values.SelectMany(value => value.Keys).Distinct(StringComparer.Ordinal)
            .Where(key => values.Skip(1).Any(other => !JsonElement.DeepEquals(values[0][key],other[key])))
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static Dictionary<string, JsonElement> CommonAttributes(List<SpatialSource> sources, string operation)
    {
        if (sources.Count == 0) return [];
        var common = Copyable(sources[0]);
        foreach (var difference in Conflicts(sources)) common.Remove(difference);
        if (operation == "split")
        {
            common.Remove("parcel_number");
            common.Remove("name");
        }
        foreach (var key in common.Where(pair => pair.Value.ValueKind == JsonValueKind.Null).Select(pair => pair.Key).ToArray())
            common.Remove(key);
        return common;
    }

    private static void Validate(SpatialCommand command, SpatialSourceSelection[] selections)
    {
        if (string.IsNullOrWhiteSpace(command.LayerId) || command.LayerId.Length > 80 || command.ScopeId == Guid.Empty
            || command.Operation is not ("draw" or "replace" or "vertices" or "reshape" or "move" or "rotate"
                or "split" or "merge" or "attributes" or "multipart" or "holes"))
            throw Invalid("Supply a layer, scope and supported editing operation.");
        var correctCount = command.Operation switch
        {
            "draw" => selections.Length == 0,
            "merge" => selections.Length is >= 2 and <= 49,
            _ => selections.Length == 1
        };
        if (!correctCount || selections.Any(source => source is null || source.FeatureId == Guid.Empty || source.BaseVersion <= 0)
            || selections.Select(source => source.FeatureId).Distinct().Count() != selections.Length)
            throw Invalid("Supply distinct source features and their approved base versions for this operation.");

        if (command.Attributes is { ValueKind: not JsonValueKind.Object }
            || command.ResultAttributes?.Any(item => item.ValueKind != JsonValueKind.Object) == true
            || command.ResultSheetRowIds?.Any(rows => rows is null || rows.Length > 250
                || rows.Contains(Guid.Empty) || rows.Distinct().Count() != rows.Length) == true
            || command.CoverageWkt is { Length: < 1 or > 500_000 })
            throw Invalid("Supply attribute objects, distinct sheet IDs and a bounded coverage geometry.");
        switch (command.Operation)
        {
            case "draw" or "replace" or "multipart" or "holes" when command.GeometryWkt is not { Length: >= 1 and <= 500_000 }:
                throw Invalid("Supply the proposed geometry as WKT.");
            case "split" or "reshape" when command.ToolWkt is not { Length: >= 1 and <= 500_000 }:
                throw Invalid("Supply the cut or reshape line as WKT.");
            case "reshape" when command.Part is < 0 || command.PathToReplace is not ("forward" or "reverse")
                    || !ValidTolerance(command.ToleranceMetres ?? DefaultTolerance):
                throw Invalid("Supply a valid part, ring direction and endpoint tolerance.");
            case "move" when !ValidCoordinate(command.DeltaX) || !ValidCoordinate(command.DeltaY):
                throw Invalid("Supply finite X and Y offsets in metres.");
            case "rotate" when !ValidCoordinate(command.PivotX) || !ValidCoordinate(command.PivotY)
                    || !ValidCoordinate(command.AngleDegrees):
                throw Invalid("Supply a finite angle and pivot point.");
            case "vertices" when command.Vertex is not { Part: >= 0, Ring: >= 0, Index: >= 0 } vertex
                    || vertex.Action is not ("add" or "move" or "remove")
                    || (vertex.Action == "remove" ? vertex.SnapTo is not null : !ValidCoordinate(vertex.X) || !ValidCoordinate(vertex.Y)):
                throw Invalid("Supply a polygon part, ring, vertex and valid edit coordinates.");
        }
    }

    private static bool ValidCoordinate(double? value) => value is >= -1e12 and <= 1e12;
    private static bool ValidTolerance(double value) => double.IsFinite(value) && value > 0;
    private static ReviewWorkflowException Invalid(string message) => new(ReviewFailure.Invalid,message);
    private static ReviewWorkflowException Missing(string message) => new(ReviewFailure.NotFound,message);

    private sealed record SpatialLayer(string GeometryType, int Srid, string? Family);
    private sealed record SpatialSource(Guid FeatureId, long Version, string? Label, JsonElement Attributes, string? Wkt, double Area);
    private sealed record ProposedShape(int Position, string? Wkt, string? EwkbHex, JsonElement? Geometry,
        double Area, double Length, int Holes, JsonElement Snaps);
    private sealed record AreaDifference(double Added, double Removed);
    private sealed record SpatialPlan(SpatialPreview Preview, ReviewDraftItem[] Items);
}
