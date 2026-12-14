using System.Text.Json;

namespace ACUD.Api.Assistant.Tools.Common;

public sealed class ToolExecutionContext
{
    public required Guid ActorId { get; init; }
    public string Language { get; init; } = "ar";
    public string? RawQuestion { get; init; }
    public string? RequestedParcel { get; set; }
    public Guid[]? AuditCleanIds { get; init; }
    public Guid[]? AuditFlaggedIds { get; init; }
    public List<Guid> ActiveFeatureIds { get; init; } = [];
    public string? ActiveScopeLabel { get; init; }
    public string? LastToolName { get; init; }
    public Guid[] LastDocumentIds { get; init; } = [];
    public string? ActiveParcelLabel { get; init; }
    public string? ActiveDistrict { get; init; }
    public string? ActiveLayoutTarget { get; init; }
    public string? ActiveDeveloper { get; init; }
    public Guid? LastExportId { get; init; }
    public Guid? LastPlanId { get; init; }
}

public interface IAssistantTool
{
    string Name { get; }
    string Description { get; }
    JsonElement ParametersSchema { get; }
    Task<ToolExecutionResult> ExecuteAsync(Guid actor, JsonElement args, ToolExecutionContext context, CancellationToken token);
}
