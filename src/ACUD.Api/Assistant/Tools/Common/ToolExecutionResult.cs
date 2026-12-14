using ACUD.Api.Controllers;

namespace ACUD.Api.Assistant.Tools.Common;

public sealed record AssistantSuggestedAction(
    string LabelEn,
    string LabelAr,
    string Prompt,
    string? ToolHint = null,
    Guid? ExportToken = null,
    Guid? PlanId = null,
    Guid? FeatureId = null);

public sealed record AssistantDocumentItem(
    string SourceType,
    Guid DocumentId,
    int VersionNo,
    Guid? FeatureId,
    string? ParcelLabel,
    string Title,
    string OriginalFilename,
    string FileExtension,
    string ContentType,
    long SizeBytes,
    DateTimeOffset UploadedAt,
    bool Approved,
    bool CanOpen,
    string? PreviewUrl,
    string? DownloadUrl,
    string? InspectUrl)
{
    [System.Text.Json.Serialization.JsonIgnore] public string? ContentDigest { get; init; }
}

public sealed record AssistantDocumentMedia(string SourceId, string Filename, string MimeType, byte[] Bytes);

public sealed record AssistantTableColumn(string Key, string LabelEn, string LabelAr, bool Numeric = false);

public sealed record AssistantTablePreview(
    Guid ExportToken,
    long TotalRows,
    int Page,
    int PageSize,
    AssistantTableColumn[] Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows,
    Dictionary<string, object?> GrandTotals);

public sealed record AssistantComparisonItem(
    string RequestedInput,
    string ResolvedEntity,
    bool RegisteredInSystem,
    int ParcelCount,
    double TotalAreaSqM,
    double NetAreaSqM,
    double TotalAreaFeddan,
    double NetAreaFeddan,
    int TransactedCount,
    double TransactedPercent,
    int LicensedCount,
    double LicensedPercent,
    int ViolationCount,
    double AvgHealthScore,
    Guid[] FeatureIds);

public sealed record AssistantComparisonPayload(
    string EntityType,
    double FeddanFactor,
    AssistantComparisonItem[] Items);

public sealed record AssistantGeometryDiff(
    double AreaBeforeSqM,
    double AreaAfterSqM,
    double DeltaPercent,
    double CentroidShiftMetres);

public sealed record AssistantHistoryEntry(
    Guid RequestId,
    string Operation,
    string Status,
    string? ActorName,
    string? ReviewerName,
    DateTimeOffset OccurredAt,
    string? Notes,
    bool IsDraft,
    AssistantGeometryDiff? GeometryDiff);

public sealed record AssistantQualityIssue(
    Guid FeatureId,
    string ParcelNumber,
    string District,
    string Category,
    int HealthScore,
    string ColorBand,
    double AreaSqM,
    int OverdueTasks,
    string[] GapCodes,
    string FixPath);

public sealed record AssistantQualityAuditPayload(
    int AuditedCount,
    int FlaggedCount,
    int CleanCount,
    int ThresholdDays,
    Dictionary<string, int> GapCounts,
    AssistantQualityIssue[] Items);

public sealed record AssistantLayoutResult(
    Guid? TemplateId,
    string TemplateName,
    string ParcelNumber,
    Guid FeatureId,
    string Orientation,
    int WidthPx,
    int HeightPx,
    string Mode,
    string SvgMarkup,
    string? BackgroundImageUrl,
    string? SlotsJson,
    string DownloadPdfUrl,
    string DownloadSvgUrl);

public sealed record AssistantOrSummary(
    int TrackedCount,
    int ReleasedCount,
    int ServiceCount,
    int HoldCount,
    double TotalValueAtRiskAddressed,
    double TotalReleaseValue,
    double TotalReleasedAreaSqM,
    double TotalReleasedAreaFeddan,
    int PopulationCovered,
    int ClustersCoveredCount,
    int ClustersTotalCount,
    int AntiCannibalizationConflictsPrevented);

public sealed record AssistantOrAssignment(
    Guid FeatureId,
    string ParcelNumber,
    string District,
    string Category,
    double HealthScore,
    string ColorBand,
    double AreaSqM,
    double ValueAtRisk,
    double ReleaseValue,
    string Action,
    string WhySelectedEn,
    string WhySelectedAr);

public sealed record AssistantOrCluster(
    string ClusterId,
    string Name,
    int Population,
    bool Covered,
    string[] ServingParcels);

public sealed record AssistantOrPayload(
    Guid PlanId,
    string Status,
    string SolverBackend,
    int SolveTimeMs,
    double OptimalityGap,
    Dictionary<string, double> Weights,
    string[] RelaxedConstraints,
    AssistantOrSummary Summary,
    AssistantOrAssignment[] Assignments,
    AssistantOrCluster[] CoveredClusters);

public sealed class ToolExecutionResult
{
    public string Status { get; init; } = "Answered"; // Answered, ChooseParcel, NoEvidence, NotRegistered
    public required string ToolName { get; init; }
    public string Mode { get; init; } = "portfolio";
    public required object SummaryFacts { get; init; }
    public string AnswerEn { get; init; } = string.Empty;
    public string AnswerAr { get; init; } = string.Empty;
    public AssistantKpi[] Kpis { get; init; } = [];
    public AssistantBreakdown[] Breakdown { get; init; } = [];
    public Dictionary<string, string>? Facts { get; init; }
    public AssistantSource[] Sources { get; init; } = [];
    public Guid[] HighlightFeatureIds { get; set; } = [];
    public double[]? HighlightExtent { get; init; }
    public string? HighlightReasonEn { get; set; }
    public string? HighlightReasonAr { get; set; }
    public Guid? ExportToken { get; init; }
    public AssistantTablePreview? Table { get; init; }
    public AssistantDocumentItem[]? Documents { get; init; }
    public bool AllowDocumentNarration { get; init; }
    public string? DocumentNotesAr { get; init; }
    public string? DocumentNotesEn { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public AssistantDocumentMedia[] DocumentMedia { get; init; } = [];
    public AssistantComparisonPayload? Comparison { get; init; }
    public AssistantHistoryEntry[]? History { get; init; }
    public AssistantQualityAuditPayload? QualityAudit { get; init; }
    public AssistantLayoutResult? Layout { get; init; }
    public AssistantOrPayload? Optimization { get; init; }
    public AssistantSuggestedAction[] Followups { get; init; } = [];
    public object[]? Matches { get; init; }

    // Updated context hints saved back into session.active_context_json
    public Guid[]? ContextFeatureIds { get; init; }
    public Guid[]? ContextAuditCleanIds { get; init; }
    public Guid[]? ContextAuditFlaggedIds { get; init; }
    public string? ContextScopeLabel { get; init; }
    public string? ContextLayoutTarget { get; init; }
    public string? ContextParcelLabel { get; init; }
    public string? ContextDistrict { get; init; }
    public string? ContextDeveloper { get; init; }
    public Guid? ContextExportId { get; init; }
    public Guid? ContextPlanId { get; init; }
}
