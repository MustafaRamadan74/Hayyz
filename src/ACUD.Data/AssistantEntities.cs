using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

[Table("assistant_sessions", Schema = "operations")]
public sealed class AssistantSessionEntity
{
    [Key, Column("session_id")]
    public Guid SessionId { get; set; }

    [Column("user_id")]
    public Guid UserId { get; set; }

    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Column("is_pinned")]
    public bool IsPinned { get; set; }

    [Column("is_archived")]
    public bool IsArchived { get; set; }

    [Column("active_context_json", TypeName = "jsonb")]
    public string ActiveContextJson { get; set; } = "{}";

    [Column("rolling_summary")]
    public string? RollingSummary { get; set; }

    [Column("message_count")]
    public int MessageCount { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }
}

[Table("assistant_messages", Schema = "operations")]
public sealed class AssistantMessageEntity
{
    [Key, Column("message_id")]
    public Guid MessageId { get; set; }

    [Column("session_id")]
    public Guid SessionId { get; set; }

    [Column("turn_index")]
    public int TurnIndex { get; set; }

    [Column("role")]
    public string Role { get; set; } = "user";

    [Column("content_text")]
    public string ContentText { get; set; } = string.Empty;

    [Column("tool_name")]
    public string? ToolName { get; set; }

    [Column("tool_params_json", TypeName = "jsonb")]
    public string? ToolParamsJson { get; set; }

    [Column("structured_payload_json", TypeName = "jsonb")]
    public string? StructuredPayloadJson { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[Table("layout_templates", Schema = "operations")]
public sealed class LayoutTemplateEntity
{
    [Key, Column("template_id")]
    public Guid TemplateId { get; set; }

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("orientation")]
    public string Orientation { get; set; } = "portrait";

    [Column("background_bytes")]
    public byte[] BackgroundBytes { get; set; } = [];

    [Column("mime_type")]
    public string MimeType { get; set; } = "image/png";

    [Column("width_px")]
    public int WidthPx { get; set; }

    [Column("height_px")]
    public int HeightPx { get; set; }

    [Column("slots_json", TypeName = "jsonb")]
    public string SlotsJson { get; set; } = "[]";

    [Column("created_by")]
    public Guid? CreatedBy { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("is_active")]
    public bool IsActive { get; set; } = true;
}

[Table("assistant_exports", Schema = "operations")]
public sealed class AssistantExportEntity
{
    [Key, Column("export_id")]
    public Guid ExportId { get; set; }

    [Column("user_id")]
    public Guid UserId { get; set; }

    [Column("tool_name")]
    public string ToolName { get; set; } = string.Empty;

    [Column("query_params", TypeName = "jsonb")]
    public string QueryParams { get; set; } = "{}";

    [Column("summary_snapshot", TypeName = "jsonb")]
    public string SummarySnapshot { get; set; } = "{}";

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("expires_at")]
    public DateTimeOffset ExpiresAt { get; set; }
}

[Table("assistant_usage_logs", Schema = "operations")]
public sealed class AssistantUsageLogEntity
{
    [Key, Column("log_id")]
    public long LogId { get; set; }

    [Column("user_id")]
    public Guid UserId { get; set; }

    [Column("tool_name")]
    public string ToolName { get; set; } = string.Empty;

    [Column("fast_path")]
    public bool FastPath { get; set; }

    [Column("prompt_tokens")]
    public int PromptTokens { get; set; }

    [Column("completion_tokens")]
    public int CompletionTokens { get; set; }

    [Column("cached_tokens")]
    public int CachedTokens { get; set; }

    [Column("latency_ms")]
    public int LatencyMs { get; set; }

    [Column("verifier_passed")]
    public bool VerifierPassed { get; set; } = true;

    [Column("status")]
    public string Status { get; set; } = "success";

    [Column("estimated_cost_usd")]
    public decimal EstimatedCostUsd { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[Table("portfolio_plans", Schema = "operations")]
public sealed class PortfolioPlanEntity
{
    [Key, Column("plan_id")]
    public Guid PlanId { get; set; }

    [Column("scope_id")]
    public Guid ScopeId { get; set; }

    [Column("created_by")]
    public Guid CreatedBy { get; set; }

    [Column("params_json", TypeName = "jsonb")]
    public string ParamsJson { get; set; } = "{}";

    [Column("result_json", TypeName = "jsonb")]
    public string ResultJson { get; set; } = "{}";

    [Column("status")]
    public string Status { get; set; } = "draft";

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[Table("parcel_followups", Schema = "operations")]
public sealed class ParcelFollowupEntity
{
    [Key, Column("followup_id")]
    public Guid FollowupId { get; set; }

    [Column("plan_id")]
    public Guid? PlanId { get; set; }

    [Column("feature_id")]
    public Guid FeatureId { get; set; }

    [Column("action_type")]
    public string ActionType { get; set; } = "track";

    [Column("status")]
    public string Status { get; set; } = "open";

    [Column("target_date")]
    public DateOnly? TargetDate { get; set; }

    [Column("notes")]
    public string? Notes { get; set; }

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }
}

internal static class AssistantModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<AssistantSessionEntity>(b =>
        {
            b.ToTable("assistant_sessions", "operations", t => t.ExcludeFromMigrations());
        });
        model.Entity<AssistantMessageEntity>(b =>
        {
            b.ToTable("assistant_messages", "operations", t => t.ExcludeFromMigrations());
        });
        model.Entity<LayoutTemplateEntity>(b =>
        {
            b.ToTable("layout_templates", "operations", t => t.ExcludeFromMigrations());
        });
        model.Entity<AssistantExportEntity>(b =>
        {
            b.ToTable("assistant_exports", "operations", t => t.ExcludeFromMigrations());
        });
        model.Entity<AssistantUsageLogEntity>(b =>
        {
            b.ToTable("assistant_usage_logs", "operations", t => t.ExcludeFromMigrations());
        });
        model.Entity<PortfolioPlanEntity>(b =>
        {
            b.ToTable("portfolio_plans", "operations", t => t.ExcludeFromMigrations());
        });
        model.Entity<ParcelFollowupEntity>(b =>
        {
            b.ToTable("parcel_followups", "operations", t => t.ExcludeFromMigrations());
        });
    }
}
