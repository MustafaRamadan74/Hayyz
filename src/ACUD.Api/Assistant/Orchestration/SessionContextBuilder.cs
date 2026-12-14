using System.Text.Json;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Orchestration;

public sealed class ActiveSessionContextState
{
    public List<Guid> ActiveFeatureIds { get; set; } = [];
    public Guid[]? AuditCleanIds { get; set; }
    public Guid[]? AuditFlaggedIds { get; set; }
    public string? ActiveScopeLabel { get; set; }
    public string? ActiveParcelLabel { get; set; }
    public string? ActiveDistrict { get; set; }
    public string? ActiveLayoutTarget { get; set; }
    public string? ActiveDeveloper { get; set; }
    public Guid[] LastDocumentIds { get; set; } = [];
    public string? LastToolName { get; set; }
    public Guid? LastExportId { get; set; }
    public Guid? LastPlanId { get; set; }
    public string PreferredLang { get; set; } = "ar";
}

public sealed record SessionSummaryDto(
    Guid SessionId,
    string Title,
    bool IsPinned,
    bool IsArchived,
    int MessageCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ActiveSessionContextState ActiveContext);

public sealed record SessionMessageDto(
    Guid MessageId,
    int TurnIndex,
    string Role,
    string ContentText,
    string? ToolName,
    JsonElement? StructuredPayload,
    DateTimeOffset CreatedAt);

public sealed record SessionDetailDto(
    SessionSummaryDto Session,
    SessionMessageDto[] Messages);

/// <summary>
/// Manages server-side persistent sessions + 3-Tier Context Continuity:
/// Tier 1: active_context_json entity memory (Zero-Stale-Data by IDs only, never historical numbers)
/// Tier 2: Sliding window of last 6 messages (3 exchanges) concise text
/// Tier 3: Rolling summary compacted cleanly past 10 exchanges (<= 150 words)
/// </summary>
public sealed class SessionContextBuilder(ACUDDbContext db)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<AssistantSessionEntity> CreateSessionAsync(Guid userId, string? title, string lang, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var entity = new AssistantSessionEntity
        {
            SessionId = Guid.NewGuid(),
            UserId = userId,
            Title = string.IsNullOrWhiteSpace(title)
                ? (string.Equals(lang, "ar", StringComparison.OrdinalIgnoreCase) ? "جلسة تحليل جديدة" : "New Analysis Session")
                : title.Trim()[..Math.Min(title.Trim().Length, 120)],
            IsPinned = false,
            IsArchived = false,
            ActiveContextJson = JsonSerializer.Serialize(new ActiveSessionContextState { PreferredLang = lang == "en" ? "en" : "ar" }, JsonOpts),
            RollingSummary = null,
            MessageCount = 0,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.AssistantSessions.Add(entity);
        await db.SaveChangesAsync(token);
        return entity;
    }

    public async Task<List<SessionSummaryDto>> ListSessionsAsync(Guid userId, string? query, int page, int pageSize, CancellationToken token)
    {
        var qNorm = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        var rows = await db.Database.SqlQuery<SessionRow>($"""
            SELECT s.session_id AS "SessionId", s.title AS "Title", s.is_pinned AS "IsPinned", s.is_archived AS "IsArchived",
                   s.message_count AS "MessageCount", s.created_at AS "CreatedAt", s.updated_at AS "UpdatedAt",
                   s.active_context_json::text AS "ActiveContextJson"
            FROM operations.assistant_sessions s
            WHERE s.user_id = {userId}
              AND NOT s.is_archived
              AND NOT (
                  s.message_count = 2
                  AND coalesce(s.active_context_json->>'lastToolName', '') = 'optimize_land_portfolio'
              )
              AND ({qNorm}::text IS NULL OR catalog.normalize_ar(s.title) LIKE '%' || catalog.normalize_ar({qNorm}) || '%')
            ORDER BY s.is_pinned DESC, s.updated_at DESC
            LIMIT {Math.Clamp(pageSize, 1, 50)} OFFSET {(Math.Max(1, page) - 1) * Math.Clamp(pageSize, 1, 50)}
            """).ToListAsync(token);

        return rows.Select(r => new SessionSummaryDto(
            r.SessionId, r.Title, r.IsPinned, r.IsArchived, r.MessageCount, r.CreatedAt, r.UpdatedAt,
            DeserializeContext(r.ActiveContextJson))).ToList();
    }

    public async Task<SessionDetailDto?> GetSessionDetailAsync(Guid sessionId, Guid userId, CancellationToken token)
    {
        var session = await db.AssistantSessions
            .AsNoTracking()
            .Where(s => s.SessionId == sessionId && s.UserId == userId && !s.IsArchived)
            .SingleOrDefaultAsync(token);
        if (session is null) return null;

        var msgs = await db.AssistantMessages
            .AsNoTracking()
            .Where(m => m.SessionId == sessionId)
            .OrderBy(m => m.TurnIndex)
            .ToListAsync(token);

        return new SessionDetailDto(
            new SessionSummaryDto(
                session.SessionId, session.Title, session.IsPinned, session.IsArchived,
                session.MessageCount, session.CreatedAt, session.UpdatedAt,
                DeserializeContext(session.ActiveContextJson)),
            msgs.Select(m => new SessionMessageDto(
                m.MessageId, m.TurnIndex, m.Role, m.ContentText, m.ToolName,
                string.IsNullOrWhiteSpace(m.StructuredPayloadJson) ? null : JsonDocument.Parse(m.StructuredPayloadJson).RootElement.Clone(),
                m.CreatedAt)).ToArray());
    }

    public async Task<bool> PatchSessionAsync(
        Guid sessionId,
        Guid userId,
        string? title,
        bool? isPinned,
        bool? isArchived,
        CancellationToken token)
    {
        var session = await db.AssistantSessions
            .Where(s => s.SessionId == sessionId && s.UserId == userId)
            .SingleOrDefaultAsync(token);
        if (session is null) return false;

        if (!string.IsNullOrWhiteSpace(title))
            session.Title = title.Trim()[..Math.Min(title.Trim().Length, 120)];
        if (isPinned is bool pin)
            session.IsPinned = pin;
        if (isArchived is bool arch)
            session.IsArchived = arch;
        session.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(token);
        return true;
    }

    public async Task<(AssistantSessionEntity Session, ToolExecutionContext ExecContext, IReadOnlyList<(string Role, string Content)> SlidingHistory)>
        LoadOrCreateContextAsync(Guid userId, Guid? sessionId, string question, string lang, CancellationToken token)
    {
        AssistantSessionEntity? session = null;
        if (sessionId is Guid sid)
        {
            session = await db.AssistantSessions
                .Where(s => s.SessionId == sid && s.UserId == userId && !s.IsArchived)
                .SingleOrDefaultAsync(token);
            if (session is null)
                throw new UnauthorizedAccessException("Session not found for current user.");
        }
        else
        {
            session = await CreateSessionAsync(userId, AutoTitle(question), lang, token);
        }

        var state = DeserializeContext(session.ActiveContextJson);
        state.PreferredLang = string.IsNullOrWhiteSpace(lang) ? state.PreferredLang : lang;

        // Keep twelve exchanges and carry forward entity pointers. Fetch current facts from their source.
        var recent = await db.AssistantMessages
            .AsNoTracking()
            .Where(m => m.SessionId == session.SessionId)
            .OrderByDescending(m => m.TurnIndex)
            .Take(24)
            .OrderBy(m => m.TurnIndex)
            .Select(m => new { m.Role, m.ContentText, m.ToolName })
            .ToListAsync(token);

        var historical = System.Text.RegularExpressions.Regex.IsMatch(question, @"(?:previous answer|earlier|what did you say|ردك السابق|قلت قبل|الإجابة السابقة|مقارنه بالقديم)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var sliding = recent.Where(m => m.ToolName != "search_documents" || m.Role == "user").Select(m => (
            m.Role,
            m.Role == "assistant"
                ? $"[tool={m.ToolName ?? "none"}] " + (historical ? TrimForWindow(m.ContentText, 650) : "[Historical result. Re-query current facts.]")
                : TrimForWindow(m.ContentText, 420)
        )).ToList();

        var execContext = new ToolExecutionContext
        {
            ActorId = userId,
            Language = state.PreferredLang,
            RawQuestion = question,
            ActiveFeatureIds = state.ActiveFeatureIds,
            AuditCleanIds = state.AuditCleanIds,
            AuditFlaggedIds = state.AuditFlaggedIds,
            ActiveScopeLabel = state.ActiveScopeLabel,
            ActiveParcelLabel = state.ActiveParcelLabel,
            LastDocumentIds = state.LastDocumentIds,
            LastToolName = state.LastToolName,
            ActiveDistrict = state.ActiveDistrict,
            ActiveLayoutTarget = state.ActiveLayoutTarget,
            ActiveDeveloper = state.ActiveDeveloper,
            LastExportId = state.LastExportId,
            LastPlanId = state.LastPlanId
        };

        return (session, execContext, sliding);
    }

    public async Task SaveTurnAsync(
        AssistantSessionEntity session,
        string userQuestion,
        string assistantText,
        ToolExecutionResult result,
        object? fullUiPayload,
        string toolParamsJson,
        CancellationToken token)
    {
        var nextTurn = session.MessageCount + 1;
        var now = DateTimeOffset.UtcNow;

        if (session.MessageCount == 0 && (session.Title is "New Analysis Session" or "جلسة تحليل جديدة" or "جلسة جديدة"))
            session.Title = AutoTitle(userQuestion);

        var userMsg = new AssistantMessageEntity
        {
            MessageId = Guid.NewGuid(),
            SessionId = session.SessionId,
            TurnIndex = nextTurn,
            Role = "user",
            ContentText = userQuestion,
            CreatedAt = now
        };

        var assistantMsg = new AssistantMessageEntity
        {
            MessageId = Guid.NewGuid(),
            SessionId = session.SessionId,
            TurnIndex = nextTurn + 1,
            Role = "assistant",
            ContentText = assistantText,
            ToolName = result.ToolName,
            ToolParamsJson = toolParamsJson,
            StructuredPayloadJson = fullUiPayload is null ? null : JsonSerializer.Serialize(fullUiPayload, JsonOpts),
            CreatedAt = now.AddMilliseconds(1)
        };

        db.AssistantMessages.Add(userMsg);
        db.AssistantMessages.Add(assistantMsg);

        // Tier 1: Persist entity IDs & active pointers into active_context_json
        var state = DeserializeContext(session.ActiveContextJson);
        state.LastToolName = result.ToolName;
        if (result.ContextAuditCleanIds is { } clean) state.AuditCleanIds = clean;
        if (result.ContextAuditFlaggedIds is { } flagged) state.AuditFlaggedIds = flagged;
        if (result.ContextLayoutTarget is { } layoutTarget) state.ActiveLayoutTarget = layoutTarget;
        if (result.ToolName == "search_documents")
            state.LastDocumentIds = (result.Documents ?? []).Where(file => file.CanOpen).Select(file => file.DocumentId).Distinct().ToArray();
        if (result.ContextFeatureIds is { } ids)
        {
            state.ActiveFeatureIds = ids.Distinct().ToList();
            state.ActiveScopeLabel = result.ContextScopeLabel;
            state.ActiveParcelLabel = result.ContextParcelLabel;
            state.ActiveDistrict = result.ContextDistrict;
            if (result.Layout is null) state.ActiveLayoutTarget = null;
        }
        if (!string.IsNullOrWhiteSpace(result.ContextParcelLabel)) state.ActiveParcelLabel = result.ContextParcelLabel;
        if (!string.IsNullOrWhiteSpace(result.ContextDistrict))
        {
            state.ActiveDistrict = result.ContextDistrict;
            if (result.ContextParcelLabel is null) state.ActiveParcelLabel = null;
        }
        if (!string.IsNullOrWhiteSpace(result.ContextDeveloper)) state.ActiveDeveloper = result.ContextDeveloper;
        if (result.ContextExportId is Guid eid) state.LastExportId = eid;
        if (result.ContextPlanId is Guid pid) state.LastPlanId = pid;

        session.ActiveContextJson = JsonSerializer.Serialize(state, JsonOpts);
        session.MessageCount = nextTurn + 1;
        session.UpdatedAt = now;

        // Tier 3: Rolling summary activation past 10 exchanges (20 messages) capped <= 150 words
        if (session.MessageCount > 20)
        {
            var older = await db.AssistantMessages
                .AsNoTracking()
                .Where(m => m.SessionId == session.SessionId && m.TurnIndex <= session.MessageCount - 6)
                .OrderByDescending(m => m.TurnIndex)
                .Take(12)
                .OrderBy(m => m.TurnIndex)
                .Select(m => new { m.Role, m.ToolName, m.ContentText })
                .ToListAsync(token);

            var toolsUsed = older.Where(o => !string.IsNullOrWhiteSpace(o.ToolName)).Select(o => o.ToolName!).Distinct();
            var userTopics = older.Where(o => o.Role == "user").Select(o => TrimForWindow(o.ContentText, 45)).TakeLast(4);
            var summary = $"Context entities: parcel={state.ActiveParcelLabel ?? "-"}, district={state.ActiveDistrict ?? "-"}, dev={state.ActiveDeveloper ?? "-"}; tools=[{string.Join(",", toolsUsed)}]; recent_topics=[{string.Join(" | ", userTopics)}]";
            var words = summary.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            session.RollingSummary = string.Join(' ', words.Take(150));
        }

        await db.SaveChangesAsync(token);
    }

    public static string AutoTitle(string question)
    {
        var trimmed = string.Join(' ', question.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return trimmed.Length <= 48 ? trimmed : trimmed[..45].TrimEnd() + "…";
    }

    private static ActiveSessionContextState DeserializeContext(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new ActiveSessionContextState();
        try { return JsonSerializer.Deserialize<ActiveSessionContextState>(json, JsonOpts) ?? new ActiveSessionContextState(); }
        catch { return new ActiveSessionContextState(); }
    }

    private static string TrimForWindow(string text, int maxLen)
    {
        var single = string.Join(' ', text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return single.Length <= maxLen ? single : single[..maxLen] + "…";
    }

    private sealed record SessionRow(
        Guid SessionId,
        string Title,
        bool IsPinned,
        bool IsArchived,
        int MessageCount,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        string ActiveContextJson);
}
