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
/// Estimates cost from configured model pricing; an alias can route to a different billing rate.
/// </summary>
public sealed class UsageTelemetryService(ACUDDbContext db, ILogger<UsageTelemetryService> logger,
    Routing.OpenRouterClient? router = null)
{
    public static decimal ComputeEstimatedCostUsd(int promptTokens, int completionTokens, int cachedTokens, bool fastPath,
        string model = "openai/gpt-4o-mini")
    {
        if (fastPath || (promptTokens == 0 && completionTokens == 0))
            return 0m;

        var clampedCached = Math.Min(Math.Max(0, cachedTokens), Math.Max(0, promptTokens));
        var uncachedPrompt = Math.Max(0, promptTokens - clampedCached);
        var (input, cache, output) = model switch
        {
            "openai/gpt-4o" => (2.50m, 1.25m, 10m),
            "~google/gemini-hydrogen-latest" or "google/gemini-4-hydrogen" => (1.50m, 1.50m, 7.50m),
            _ => (0.15m, 0.075m, 0.60m)
        };
        var cost = (uncachedPrompt * input + clampedCached * cache + Math.Max(0, completionTokens) * output) / 1_000_000m;
        return Math.Round(cost, 6);
    }

    public async Task<decimal> RecordAsync(UsageTelemetryRecord entry, CancellationToken token)
    {
        var cost = ComputeEstimatedCostUsd(entry.PromptTokens, entry.CompletionTokens, entry.CachedTokens,
            entry.FastPath && entry.PromptTokens == 0 && entry.CompletionTokens == 0,
            router?.Model ?? "openai/gpt-4o-mini");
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
