using System.Text.Json;

namespace ACUD.Api.Assistant.Routing;

public sealed record StrictToolSchema(string Name, string Description, JsonElement Parameters);

/// <summary>
/// Central registry of the 10 strictly typed deterministic tools exposed to OpenRouter (strict: true).
/// Note: Under OpenAI/OpenRouter strict JSON Schema rules, every property must appear in "required"
/// and optional properties use nullable union types with "additionalProperties": false.
/// </summary>
public static class ToolDefinitionRegistry
{
    public static readonly IReadOnlyList<StrictToolSchema> All =
    [
        Define(
            "search_parcels",
            "Search parcels by Arabic or English parcel code, district, developer, land use, area (m2 or Feddan at 4200.8335 m2/Feddan), or license status.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "query": { "type": ["string", "null"] },
                "district": { "type": ["string", "null"] },
                "developer": { "type": ["string", "null"] },
                "landuse": { "type": ["string", "null"] },
                "min_area_m2": { "type": ["number", "null"] },
                "max_area_m2": { "type": ["number", "null"] },
                "min_area_feddan": { "type": ["number", "null"] },
                "max_area_feddan": { "type": ["number", "null"] },
                "license_status": { "type": ["string", "null"] },
                "is_all_parcels": { "type": ["boolean", "null"] }
              },
              "required": ["query","district","developer","landuse","min_area_m2","max_area_m2","min_area_feddan","max_area_feddan","license_status","is_all_parcels"]
            }
            """),
        Define(
            "search_documents",
            "Unified search across parcel documents (PDF, images, Excel), CAD/DWG intake sources, Shapefile import jobs, and staged spreadsheets.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "query": { "type": "string" },
                "parcel_id": { "type": ["string", "null"] },
                "file_type": { "type": ["string", "null"] },
                "include_unapproved": { "type": ["boolean", "null"] }
              },
              "required": ["query","parcel_id","file_type","include_unapproved"]
            }
            """),
        Define(
            "get_dashboard_metrics",
            "Fetch deterministic portfolio KPIs (total parcels, transacted, untransacted, utility, licensing progress, PendingReviewCount, PendingRemovalCount) matching official Dashboard.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "district": { "type": ["string", "null"] },
                "landuse": { "type": ["string", "null"] },
                "date_from": { "type": ["string", "null"] },
                "date_to": { "type": ["string", "null"] }
              },
              "required": ["district","landuse","date_from","date_to"]
            }
            """),
        Define(
            "generate_parcel_layout",
            "Generate a precision vector CAD/cartographic SVG & PDF parcel sheet in EPSG:22992, optionally overlaying an approved template with background masking.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "parcel_id": { "type": "string" },
                "template_name": { "type": ["string", "null"] },
                "format": { "type": ["string", "null"], "enum": ["svg", "pdf", null] }
              },
              "required": ["parcel_id","template_name","format"]
            }
            """),
        Define(
            "compare_entities",
            "Deterministic side-by-side comparison of 2 or more parcels, districts, or real estate developers (counts, m2, Feddan, transacted %, licensed %, health scores).",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "entity_type": { "type": "string", "enum": ["parcel", "district", "developer"] },
                "entity_ids": { "type": "array", "items": { "type": "string" } }
              },
              "required": ["entity_type","entity_ids"]
            }
            """),
        Define(
            "query_filtered_table",
            "Execute a complex multi-filter parcel table query or full 'All Parcels' inventory with server-side pagination (50/page) and Streaming Excel / Chunked PDF export token.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "filters": {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "district": { "type": ["string", "null"] },
                    "developer": { "type": ["string", "null"] },
                    "landuse": { "type": ["string", "null"] },
                    "category": { "type": ["string", "null"], "enum": ["transacted", "untransacted", "utility", null] },
                    "license_status": { "type": ["string", "null"] },
                    "min_area_m2": { "type": ["number", "null"] },
                    "max_area_m2": { "type": ["number", "null"] },
                    "min_area_feddan": { "type": ["number", "null"] },
                    "max_area_feddan": { "type": ["number", "null"] },
                    "search": { "type": ["string", "null"] }
                  },
                  "required": ["district","developer","landuse","category","license_status","min_area_m2","max_area_m2","min_area_feddan","max_area_feddan","search"]
                },
                "sort_by": { "type": ["string", "null"] },
                "sort_order": { "type": ["string", "null"], "enum": ["asc", "desc", null] },
                "page": { "type": "integer" },
                "page_size": { "type": "integer" }
              },
              "required": ["filters","sort_by","sort_order","page","page_size"]
            }
            """),
        Define(
            "get_parcel_history",
            "Retrieve complete parcel audit timeline including PostGIS geometry diffs (area before/after, % delta, centroid shift in metres) and gated drafts.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "parcel_id": { "type": "string" },
                "include_drafts": { "type": ["boolean", "null"] }
              },
              "required": ["parcel_id","include_drafts"]
            }
            """),
        Define(
            "run_data_quality_audit",
            "Run category-aware spatial & administrative data quality audit across parcels (missing docs/developer/license on transacted only, invalid geometries, overdue tasks).",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "district": { "type": ["string", "null"] },
                "category": { "type": ["string", "null"], "enum": ["transacted", "untransacted", "utility", null] },
                "threshold_days": { "type": ["integer", "null"] }
              },
              "required": ["district","category","threshold_days"]
            }
            """),
        Define(
            "generate_executive_brief",
            "Compile an official print-ready executive briefing strictly grounded in ACUD database & health score metrics for portfolio, district, or parcel level.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "level": { "type": "string", "enum": ["portfolio", "district", "parcel"] },
                "target_id": { "type": ["string", "null"] },
                "language": { "type": ["string", "null"], "enum": ["ar", "en", null] }
              },
              "required": ["level","target_id","language"]
            }
            """),
        Define(
            "optimize_land_portfolio",
            "Run isolated Google OR-Tools MILP engine to compute mathematically optimal land portfolio actions (follow-up tracking, release without cannibalization, 800m MCLP service placement).",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "district": { "type": ["string", "null"] },
                "w_risk": { "type": ["number", "null"] },
                "w_release": { "type": ["number", "null"] },
                "w_service": { "type": ["number", "null"] },
                "max_tracking_capacity": { "type": ["integer", "null"] },
                "anti_cannibalization_dist": { "type": ["number", "null"] }
              },
              "required": ["district","w_risk","w_release","w_service","max_tracking_capacity","anti_cannibalization_dist"]
            }
            """)
    ];

    public static object[] BuildOpenRouterToolsPayload() =>
        All.Select(t => new
        {
            type = "function",
            function = new
            {
                name = t.Name,
                description = t.Description,
                strict = true,
                parameters = t.Parameters
            }
        }).ToArray();

    public static bool AcceptsArguments(string name, JsonElement arguments)
    {
        var tool = All.FirstOrDefault(candidate => candidate.Name == name);
        return tool is not null && Matches(tool.Parameters, arguments);
    }

    // Validate the schema subset used by this fixed catalog before invoking a tool.
    private static bool Matches(JsonElement schema, JsonElement value)
    {
        var type = schema.GetProperty("type");
        var validType = type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Any(candidate => IsType(candidate.GetString(), value))
            : IsType(type.GetString(), value);
        if (!validType) return false;
        if (schema.TryGetProperty("enum", out var values) && !values.EnumerateArray().Any(candidate => JsonElement.DeepEquals(candidate, value)))
            return false;

        if (value.ValueKind == JsonValueKind.Object)
        {
            var properties = schema.GetProperty("properties");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var supplied in value.EnumerateObject())
            {
                if (!seen.Add(supplied.Name) || !properties.TryGetProperty(supplied.Name, out var propertySchema) ||
                    !Matches(propertySchema, supplied.Value)) return false;
            }
            return schema.GetProperty("required").EnumerateArray().All(required => seen.Contains(required.GetString()!));
        }

        return value.ValueKind != JsonValueKind.Array ||
            value.EnumerateArray().All(item => Matches(schema.GetProperty("items"), item));
    }

    private static bool IsType(string? type, JsonElement value) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number),
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        _ => false
    };

    private static StrictToolSchema Define(string name, string description, string schemaJson)
    {
        using var doc = JsonDocument.Parse(schemaJson);
        return new StrictToolSchema(name, description, doc.RootElement.Clone());
    }
}
