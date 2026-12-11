using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Orchestration;

public sealed record UsageTelemetryRecord(
    Guid UserId,
    string ToolName,
    bool FastPath,
    int PromptTokens,
    int CompletionTokens,
    int CachedTokens,
    int LatencyMs,
    bool VerifierPassed,
    string Status);

/// <summary>
/// Logs real-time OpenRouter token usage, prompt cache savings, latency, and hallucination guard checks.
/// Pricing baseline for openai/gpt-4o-mini: $0.15 / 1M uncached input, $0.075 / 1M cached input, $0.60 / 1M output.
/// </summary>
public sealed class UsageTelemetryService(ACUDDbContext db, ILogger<UsageTelemetryService> logger)
{
    public static decimal ComputeEstimatedCostUsd(int promptTokens, int completionTokens, int cachedTokens, bool fastPath)
    {
        if (fastPath || (promptTokens == 0 && completionTokens == 0))
            return 0m;

        var clampedCached = Math.Min(Math.Max(0, cachedTokens), Math.Max(0, promptTokens));
        var uncachedPrompt = Math.Max(0, promptTokens - clampedCached);
        var cost = (uncachedPrompt * 0.15m / 1_000_000m)
                 + (clampedCached * 0.075m / 1_000_000m)
                 + (Math.Max(0, completionTokens) * 0.60m / 1_000_000m);
        return Math.Round(cost, 6);
    }

    public async Task<decimal> RecordAsync(UsageTelemetryRecord entry, CancellationToken token)
    {
        var cost = ComputeEstimatedCostUsd(entry.PromptTokens, entry.CompletionTokens, entry.CachedTokens, entry.FastPath);
        try
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO operations.assistant_usage_logs
                    (user_id, tool_name, fast_path, prompt_tokens, completion_tokens, cached_tokens, latency_ms, verifier_passed, status, estimated_cost_usd)
                VALUES
                    ({entry.UserId}, {entry.ToolName}, {entry.FastPath}, {entry.PromptTokens}, {entry.CompletionTokens},
                     {entry.CachedTokens}, {entry.LatencyMs}, {entry.VerifierPassed}, {entry.Status}, {cost})
                """, token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not persist assistant usage telemetry log for user {UserId}.", entry.UserId);
        }
        return cost;
    }
}
