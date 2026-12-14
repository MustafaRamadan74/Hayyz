using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Assistant.Routing;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Assistant.Tools.Implementations;
using ACUD.Api.Controllers;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Orchestration;

public sealed record OrchestratorRequest(
    Guid ActorId,
    string Question,
    string? Parcel,
    Guid? FeatureId,
    Guid? SessionId,
    string Lang,
    string? ActionOverride);

public sealed record OrchestratorResponse(
    Guid SessionId,
    string SessionTitle,
    string Provider,
    bool FastPath,
    int PromptTokens,
    int CompletionTokens,
    int CachedTokens,
    decimal EstimatedCostUsd,
    int LatencyMs,
    bool VerifierPassed,
    ToolExecutionResult Result,
    string FinalNarrative);

/// <summary>
/// Central 7-Layer Deterministic Request Lifecycle Orchestrator:
/// Security -> Session Context (3-Tier) -> FastPath ($0) -> OpenRouter Router (strict:true) ->
/// Deterministic Typed Tool -> Sentence-Buffered NumericFactVerifier -> Persistence & Telemetry.
/// </summary>
public sealed partial class AssistantOrchestrator(
    ACUDDbContext db,
    SessionContextBuilder sessions,
    FastPathDetector fastPath,
    OpenRouterClient openRouter,
    IEnumerable<IAssistantTool> tools,
    NumericFactVerifier verifier,
    UsageTelemetryService telemetry,
    ILogger<AssistantOrchestrator> logger)
{
    private readonly Dictionary<string, IAssistantTool> _toolMap =
        tools.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

    public Task<OrchestratorResponse> ExecuteAsync(OrchestratorRequest request, CancellationToken token) =>
        RunCoreAsync(request, emitSse: null, token);

    public Task<OrchestratorResponse> StreamAsync(
        OrchestratorRequest request,
        Func<string, object, Task> emitSse,
        CancellationToken token) =>
        RunCoreAsync(request, emitSse, token);

    private async Task<OrchestratorResponse> RunCoreAsync(
        OrchestratorRequest request,
        Func<string, object, Task>? emitSse,
        CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        var lang = Regex.IsMatch(request.Question, @"[\u0600-\u06FF\u0750-\u077F\u08A0-\u08FF\uFB50-\uFDFF\uFE70-\uFEFF]") ? "ar"
            : Regex.IsMatch(request.Question, @"[A-Za-z]") ? "en" : request.Lang == "en" ? "en" : "ar";
        var isArabic = lang == "ar";

        if (emitSse is not null)
        {
            await emitSse("status", new
            {
                step = "routing",
                message = isArabic ? "جارٍ فهم السؤال وتحديد المسار..." : "Understanding request..."
            });
        }

        var (session, execContext, sliding) = await sessions.LoadOrCreateContextAsync(
            request.ActorId, request.SessionId, request.Question, lang, token);

        var explicitParcel = request.Parcel ?? request.FeatureId?.ToString("D");
        execContext.RequestedParcel = explicitParcel;
        var fastRoute = FastPathDetector.TryAction(request.ActionOverride, execContext);

        string toolName;
        JsonElement toolArgs;
        bool isFastPath = fastRoute is not null;
        int promptTokens = 0, completionTokens = 0, cachedTokens = 0;
        string routeStatus = "fast_path";
        string provider = "acud-db";

        if (fastRoute is not null)
        {
            toolName = fastRoute.ToolName;
            toolArgs = fastRoute.Arguments;
        }
        else
        {
            // Layer 4: OpenRouter tool selection for requests without a deterministic route.
            var decision = await openRouter.RouteAsync(
                request.Question, explicitParcel, execContext, sliding, session.RollingSummary, token);

            promptTokens += decision.PromptTokens;
            completionTokens += decision.CompletionTokens;
            cachedTokens += decision.CachedTokens;
            routeStatus = decision.Status;

            if (decision.Succeeded && decision.ToolName is { } routed &&
                (_toolMap.ContainsKey(routed) || routed == "clarify_request"))
            {
                toolName = routed;
                toolArgs = decision.Arguments;
                if (routed == "generate_parcel_layout" && execContext.ActiveScopeLabel is not null
                    && explicitParcel is null && ReferencesPreviousResults(request.Question)
                    && !ParcelHintRegex().IsMatch(FastPathDetector.NormalizeDigits(request.Question))
                    && ExtractDistrict(request.Question) is null && !PortfolioScopeRegex().IsMatch(request.Question))
                {
                    var values = toolArgs.Deserialize<Dictionary<string, JsonElement>>()!;
                    values["parcel_id"] = JsonSerializer.SerializeToElement("previous_results");
                    toolArgs = JsonSerializer.SerializeToElement(values);
                }
                provider = openRouter.Model;
            }
            else
            {
                // Layer 2.3 Offline / Circuit Breaker Deterministic Routing Fallback
                var fallback = RouteOffline(request, execContext);
                toolName = fallback?.ToolName ?? "clarify_request";
                toolArgs = fallback?.Arguments ?? default;
                provider = "acud-db";
            }
        }

        if (!isFastPath && LayoutRegex().IsMatch(request.Question) && explicitParcel is null &&
            !ParcelHintRegex().IsMatch(request.Question) && ExtractDistrict(request.Question) is null &&
            (execContext.AuditCleanIds is not null || execContext.LastToolName == "run_data_quality_audit") &&
            (CleanAuditRegex().IsMatch(request.Question) ||
                (execContext.LastToolName == "run_data_quality_audit" && ReferencesPreviousResults(request.Question))))
        {
            var auditTarget = CleanAuditRegex().IsMatch(request.Question) ? "audit:clean" : "audit:flagged";
            var values = toolName == "generate_parcel_layout"
                ? toolArgs.Deserialize<Dictionary<string, JsonElement>>()!
                : new Dictionary<string, JsonElement>();
            values["parcel_id"] = JsonSerializer.SerializeToElement(auditTarget);
            toolName = "generate_parcel_layout";
            toolArgs = JsonSerializer.SerializeToElement(values);
        }
        if (!isFastPath && toolName != "search_documents" && SearchDocumentsTool.AsksForVersions(request.Question)
            && (DocRegex().IsMatch(request.Question) || execContext.LastToolName == "search_documents"))
        {
            var versionRoute = DocumentRoute(request.Question, explicitParcel, readContent: false);
            toolName = versionRoute.ToolName;
            toolArgs = versionRoute.Arguments;
        }

        if (emitSse is not null)
        {
            await emitSse("status", new
            {
                step = "executing",
                toolName,
                message = (isArabic ? "جارٍ الاستعلام الحتمي من قاعدة بيانات ACUD..." : "Executing deterministic query on ACUD database...")
            });
        }

        // Layer 5: Execute Deterministic Tool strictly under actor's effective grants
        var result = _toolMap.TryGetValue(toolName, out var tool)
            ? await tool.ExecuteAsync(request.ActorId, toolArgs, execContext, token)
            : Clarification(toolArgs);
        var fallbackNarrative = isArabic ? result.AnswerAr : result.AnswerEn;
        await ApplyExplicitMapFocusAsync(request, result, token);

        var sessionTitle = session.MessageCount == 0 ? SessionContextBuilder.AutoTitle(request.Question) : session.Title;
        // Emit structured data immediately (typically < 150ms for SQL tools!) BEFORE narration
        if (emitSse is not null)
        {
            await emitSse("data", BuildUiPayload(session.SessionId, sessionTitle, provider, result, isArabic, includeNarrative: false));
        }

        // Layer 6: Narration + Sentence-Buffered Hallucination Guard
        string finalNarrative = fallbackNarrative;
        bool guardIntercepted = false;
        bool verifierPassed = true;

        var narrateDocuments = result.AllowDocumentNarration && openRouter.DocumentAnalysisEnabled;
        if (openRouter.IsConfigured && result.Status == "Answered" &&
            (narrateDocuments || (!isFastPath && result.Mode is not ("document_content" or "documents"))))
        {
            if (emitSse is not null)
            {
                await emitSse("status", new
                {
                    step = "narrating",
                    message = isArabic ? "جارٍ صياغة الملخص التحليلي الموثق..." : "Synthesizing grounded executive summary..."
                });
            }

            var (candidate, streamCompleted) = await Narrate(includeMedia: true);
            var accepted = IsVerified(candidate, streamCompleted);
            if (!accepted && result.DocumentMedia.Length > 0
                && JsonSerializer.SerializeToElement(result.SummaryFacts).GetProperty("excerpts").EnumerateArray()
                    .Any(source => !string.IsNullOrWhiteSpace(source.GetProperty("Text").GetString())))
            {
                (candidate, streamCompleted) = await Narrate(includeMedia: false);
                accepted = IsVerified(candidate, streamCompleted);
            }

            bool IsVerified(string answer, bool completed) => completed && answer.Length >= 10
                && verifier.VerifyText(answer, result).Passed && MatchesOutputLanguage(answer, isArabic)
                && (!narrateDocuments || NumericFactVerifier.UsesRecordedCitations(answer, result));

            async Task<(string Candidate, bool Completed)> Narrate(bool includeMedia)
            {
                var accumulated = new StringBuilder();
                try
                {
                    await foreach (var chunk in openRouter.StreamNarrateAsync(request.Question, result, lang, token, includeMedia))
                    {
                        if (chunk.Completed)
                        {
                            promptTokens += chunk.PromptTokens;
                            completionTokens += chunk.CompletionTokens;
                            cachedTokens += chunk.CachedTokens;
                            return (accumulated.ToString().Trim(), true);
                        }
                        accumulated.Append(chunk.Delta);
                    }
                }
                catch (Exception exception) when (!token.IsCancellationRequested &&
                    exception is IOException or HttpRequestException or OperationCanceledException)
                {
                    logger.LogWarning("OpenRouter narration ended before completion ({ErrorType}).", exception.GetType().Name);
                }
                return ("", false);
            }

            if (streamCompleted && candidate.Length >= 10)
            {
                verifierPassed = accepted;
                guardIntercepted = !verifierPassed;
                if (verifierPassed)
                {
                    var notes = isArabic ? result.DocumentNotesAr : result.DocumentNotesEn;
                    finalNarrative = string.IsNullOrWhiteSpace(notes) ? candidate : candidate + "\n\n" + notes;
                    provider = openRouter.Model;
                }
            }
            if (guardIntercepted)
                logger.LogInformation("Narration fell back to database evidence after validation.");

        }

        if (emitSse is not null)
            await emitSse("delta", new { text = finalNarrative });

        // Persist message exchange & update 3-Tier Context (Tier 1 entity pointers + Tier 3 rolling summary)
        var effectiveResult = new ToolExecutionResult
        {
            Status = result.Status,
            ToolName = result.ToolName,
            Mode = result.Mode,
            SummaryFacts = result.SummaryFacts,
            AnswerEn = isArabic ? result.AnswerEn : finalNarrative,
            AnswerAr = isArabic ? finalNarrative : result.AnswerAr,
            Kpis = result.Kpis,
            Breakdown = result.Breakdown,
            Facts = result.Facts,
            Sources = result.Sources,
            HighlightFeatureIds = result.HighlightFeatureIds,
            HighlightExtent = result.HighlightExtent,
            HighlightReasonEn = result.HighlightReasonEn,
            HighlightReasonAr = result.HighlightReasonAr,
            ExportToken = result.ExportToken,
            Table = result.Table,
            Documents = result.Documents,
            Comparison = result.Comparison,
            History = result.History,
            QualityAudit = result.QualityAudit,
            Layout = result.Layout,
            Optimization = result.Optimization,
            Followups = result.Followups,
            Matches = result.Matches,
            ContextFeatureIds = result.ContextFeatureIds,
            ContextAuditCleanIds = result.ContextAuditCleanIds,
            ContextAuditFlaggedIds = result.ContextAuditFlaggedIds,
            ContextScopeLabel = result.ContextScopeLabel,
            ContextLayoutTarget = result.ContextLayoutTarget,
            ContextParcelLabel = result.ContextParcelLabel,
            ContextDistrict = result.ContextDistrict,
            ContextDeveloper = result.ContextDeveloper,
            ContextExportId = result.ContextExportId,
            ContextPlanId = result.ContextPlanId
        };

        var savedPayload = BuildUiPayload(session.SessionId, sessionTitle, provider, effectiveResult, isArabic);
        await sessions.SaveTurnAsync(
            session,
            request.Question,
            finalNarrative,
            effectiveResult,
            savedPayload,
            toolArgs.ValueKind != JsonValueKind.Undefined ? toolArgs.GetRawText() : "{}",
            token);

        sw.Stop();
        var latencyMs = (int)sw.ElapsedMilliseconds;
        var deliveredVerified = !guardIntercepted ? verifierPassed : verifier.VerifyText(finalNarrative, effectiveResult).Passed;
        var costUsd = await telemetry.RecordAsync(new UsageTelemetryRecord(
            request.ActorId,
            toolName,
            isFastPath,
            promptTokens,
            completionTokens,
            cachedTokens,
            latencyMs,
            !guardIntercepted,
            !guardIntercepted ? routeStatus : "hallucination_blocked"), token);

        if (emitSse is not null)
        {
            await emitSse("done", new
            {
                sessionId = session.SessionId,
                sessionTitle = session.Title,
                provider,
                fastPath = isFastPath,
                promptTokens,
                completionTokens,
                cachedTokens,
                estimatedCostUsd = costUsd,
                latencyMs,
                verifierPassed = deliveredVerified,
                hallucinationBlocked = guardIntercepted
            });
        }

        return new OrchestratorResponse(
            session.SessionId, session.Title, provider, isFastPath,
            promptTokens, completionTokens, cachedTokens, costUsd, latencyMs, deliveredVerified,
            effectiveResult, finalNarrative);
    }

    private static object BuildUiPayload(Guid sessionId, string sessionTitle, string provider, ToolExecutionResult r, bool isArabic, bool includeNarrative = true) => new
    {
        sessionId,
        sessionTitle,
        status = r.Status,
        toolName = r.ToolName,
        mode = r.Mode,
        provider,
        answerEn = includeNarrative ? r.AnswerEn : null,
        answerAr = includeNarrative ? r.AnswerAr : null,
        kpis = r.Kpis,
        breakdown = r.Breakdown,
        facts = r.Facts,
        sources = r.Sources,
        highlightFeatureIds = r.HighlightFeatureIds,
        highlightExtent = r.HighlightExtent,
        highlightReasonEn = r.HighlightReasonEn,
        highlightReasonAr = r.HighlightReasonAr,
        exportToken = r.ExportToken,
        table = r.Table,
        documents = r.Documents,
        comparison = r.Comparison,
        history = r.History,
        qualityAudit = r.QualityAudit,
        layout = r.Layout,
        optimization = r.Optimization,
        followups = r.Followups,
        matches = r.Matches,
        lang = isArabic ? "ar" : "en"
    };

    private static bool MatchesOutputLanguage(string text, bool arabic)
    {
        var letters = text.Count(char.IsLetter);
        var arabicLetters = Regex.Matches(text, @"[\u0620-\u064A\u066E-\u06D3]").Count;
        return letters == 0 || (arabic ? arabicLetters * 10 >= letters : arabicLetters * 2 < letters);
    }

    private FastPathRoute? RouteOffline(OrchestratorRequest request, ToolExecutionContext context)
    {
        var documentQuestion = DocumentEvidence.IsContentQuestion(request.Question)
            || (context.LastDocumentIds.Length > 0 && context.LastToolName == "search_documents" && DocumentEvidence.IsDocumentFollowup(request.Question));
        var namedDocument = SearchDocumentsTool.FilenameQuery(request.Question) is not null;
        var layoutQuestion = !namedDocument && (LayoutRegex().IsMatch(request.Question) || DrawPrevious(request.Question))
            && !DocumentEvidence.IsContentQuestion(request.Question);
        var currentParcel = ParcelHintRegex().Match(FastPathDetector.NormalizeDigits(request.Question));
        var parcelHint = currentParcel.Success ? currentParcel.Value : request.Parcel;
        var exactDocumentScope = !layoutQuestion && DocRegex().IsMatch(request.Question)
            && Regex.IsMatch(FastPathDetector.NormalizeDigits(request.Question), @"(?:parcel|قطعة).*?\d", RegexOptions.IgnoreCase);
        var parcelFollowup = !currentParcel.Success && context.ActiveParcelLabel is { Length: > 0 }
            && Regex.IsMatch(request.Question, @"(?:مساحتها|حالته[ا]?|ترخيصها|مطورها|\bits\s+(?:area|status|licen[cs]e|developer)\b)", RegexOptions.IgnoreCase);
        return layoutQuestion ? BuildDeterministicFallbackRoute(request.Question, parcelHint, context)
            : documentQuestion || exactDocumentScope || namedDocument
            ? DocumentRoute(request.Question, request.Parcel, documentQuestion)
            : DistrictListRegex().IsMatch(request.Question) ? JsonRoute("search_parcels", new { district_summary = true })
            : ExtractDistrict(request.Question) is not null && !currentParcel.Success
                ? BuildDeterministicFallbackRoute(request.Question, null, context)
            : parcelFollowup ? JsonRoute("search_parcels", new { query = context.ActiveParcelLabel })
            : fastPath.TryDetect(request.Question, parcelHint, request.FeatureId, null, context)
                ?? BuildDeterministicFallbackRoute(request.Question, parcelHint, context);

    }

    private static FastPathRoute DocumentRoute(string question, string? parcel, bool readContent = true)
    {
        var normalized = FastPathDetector.NormalizeDigits(question);
        var namedFile = SearchDocumentsTool.FilenameQuery(normalized);
        var targetText = namedFile is null ? normalized : normalized.Replace(namedFile, " ", StringComparison.OrdinalIgnoreCase);
        var target = ParcelHintRegex().Match(targetText).Value;
        var format = DocumentFormatRegex().Match(normalized).Value.ToLowerInvariant();
        return JsonRoute("search_documents", new {
            query = "", parcel_id = target.Length > 0 ? target : parcel,
            file_type = format.Length == 0 ? null : format, include_unapproved = true, read_content = readContent
        });
    }

    private static FastPathRoute? BuildDeterministicFallbackRoute(string question, string? parcel, ToolExecutionContext context)
    {
        var q = FastPathDetector.NormalizeDigits(question);
        var pMatches = ParcelHintRegex().Matches(q);

        if (DocumentEvidence.IsContentQuestion(q)) return DocumentRoute(q, parcel);

        if (CompareRegex().IsMatch(q))
        {
            var ids = pMatches.Count >= 2
                ? pMatches.Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray()
                : pMatches.Count == 1 && !string.IsNullOrWhiteSpace(context.ActiveParcelLabel)
                    ? [context.ActiveParcelLabel!, pMatches[0].Value]
                    : ExtractDistrictOrDevPair(q);
            var eType = pMatches.Count >= 1 ? "parcel" : (DevRegex().IsMatch(q) ? "developer" : "district");
            if (ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) return null;
            return JsonRoute("compare_entities", new { entity_type = eType, entity_ids = ids });
        }

        if (LayoutRegex().IsMatch(q) || DrawPrevious(q))
        {
            var explicitParcels = pMatches.Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var districtTarget = ExtractDistrict(q);
            var groupReference = Regex.IsMatch(q, @"(?:المنطق[هة]\s*(?:دي|هذه)|الحي\s*(?:ده|دا|هذا)|(?:this|that)\s+(?:district|area))", RegexOptions.IgnoreCase);
            var usePreviousSet = explicitParcels.Length == 0 && districtTarget is null
                && !PortfolioScopeRegex().IsMatch(q) && !groupReference
                && (ReferencesPreviousResults(q)
                    || (context.ActiveScopeLabel is not null && context.ActiveLayoutTarget is null));
            var pid = explicitParcels.Length > 0 ? string.Join(',', explicitParcels)
                : districtTarget is not null ? "district:" + districtTarget
                : PortfolioScopeRegex().IsMatch(q) ? "portfolio:all"
                : groupReference && context.ActiveDistrict is { } districtContext ? "district:" + districtContext
                : (context.LastToolName == "generate_parcel_layout" ? context.ActiveLayoutTarget : null)
                ?? context.ActiveParcelLabel
                ?? (context.ActiveDistrict is { } active ? "district:" + active : null)
                ?? (context.ActiveFeatureIds.Count > 1 ? string.Join(',', context.ActiveFeatureIds) : null)
                ?? parcel;
            var byArea = Regex.IsMatch(q, @"(?:حسب المساحة|بالمساحة|على أساس المساحة|by area|area-weighted)", RegexOptions.IgnoreCase);
            var namedTemplate = Regex.Match(q, """["«]([^"»]+)["»]""");
            return JsonRoute("generate_parcel_layout", new { parcel_id = usePreviousSet ? null : pid,
                feature_ids = usePreviousSet ? context.ActiveFeatureIds.ToArray() : null,
                scope_label = usePreviousSet ? context.ActiveScopeLabel : null,
                template_name = namedTemplate.Success ? namedTemplate.Groups[1].Value : null, by_area = byArea, format = "pdf" });
        }

        if (HistoryRegex().IsMatch(q))
        {
            var pid = !string.IsNullOrWhiteSpace(parcel) ? parcel : pMatches.FirstOrDefault()?.Value ?? context.ActiveParcelLabel;
            if (string.IsNullOrWhiteSpace(pid)) return null;
            return JsonRoute("get_parcel_history", new { parcel_id = pid, include_drafts = true });
        }

        if (AuditRegex().IsMatch(q))
        {
            var category = Regex.IsMatch(q, @"غير\s+(?:ال)?(?:متعامل|متصرف)|untransacted", RegexOptions.IgnoreCase)
                ? "untransacted"
                : Regex.IsMatch(q, @"(?:متعامل|متصرف|transacted)", RegexOptions.IgnoreCase) ? "transacted" : null;
            var days = Regex.Match(q, @"(\d{1,3})\s*(?:يوم|أيام|ايام|days?)", RegexOptions.IgnoreCase);
            var threshold = days.Success && int.TryParse(days.Groups[1].Value, out var parsedDays)
                ? Math.Clamp(parsedDays, 1, 365) : 7;
            return JsonRoute("run_data_quality_audit", new { district = ExtractDistrict(q) ?? context.ActiveDistrict, category, threshold_days = threshold });
        }

        if (DocRegex().IsMatch(q))
        {
            var pid = !string.IsNullOrWhiteSpace(parcel) ? parcel : (pMatches.FirstOrDefault()?.Value ?? context.ActiveParcelLabel);
            var format = DocumentFormatRegex().Match(q).Value.ToLowerInvariant();
            var fileType = format.Length == 0 ? null : format;
            return JsonRoute("search_documents", new { query = pid ?? (fileType is null ? q : ""), parcel_id = pid, file_type = fileType, include_unapproved = true });
        }

        if (MetricsRegex().IsMatch(q) && !q.Contains("موجز", StringComparison.Ordinal))
            return JsonRoute("get_dashboard_metrics", new { district = ExtractDistrict(q), landuse = (string?)null, date_from = (string?)null, date_to = (string?)null });

        if (BriefRegex().IsMatch(q))
            return JsonRoute("generate_executive_brief", new { level = !string.IsNullOrWhiteSpace(context.ActiveParcelLabel) && pMatches.Count > 0 ? "parcel" : "portfolio", target_id = pMatches.FirstOrDefault()?.Value, language = context.Language });


        if (TableRegex().IsMatch(q))
        {
            var category = q.Contains("غير المتصرف", StringComparison.Ordinal) ? "untransacted" :
                q.Contains("المتصرف", StringComparison.Ordinal) ? "transacted" : null;
            var sortBy = q.Contains("بالمساحة", StringComparison.Ordinal) ? "area_sqm" : "parcel_number";
            return JsonRoute("query_filtered_table", new { filters = new { district = ExtractDistrict(q), developer = (string?)null, landuse = (string?)null, category, license_status = (string?)null, min_area_m2 = (double?)null, max_area_m2 = (double?)null, min_area_feddan = (double?)null, max_area_feddan = (double?)null, search = (string?)null }, sort_by = sortBy, sort_order = "asc", page = 1, page_size = 50 });
        }

        var district = ExtractDistrict(q);
        var developer = ExtractDistrictOrDevPair(q).FirstOrDefault(value => !IsKnownDistrict(value));
        var landuse = q.Contains("تجاري", StringComparison.Ordinal) ? "تجاري" : q.Contains("المرافق", StringComparison.Ordinal) ? "مرافق" : null;
        var unlicensed = q.Contains("غير المرخص", StringComparison.Ordinal) || q.Contains("unlicensed", StringComparison.OrdinalIgnoreCase);
        var limit = MinimumFeddansRegex().Match(q);
        double? minimumFeddans = limit.Success && double.TryParse(limit.Groups[1].Value, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        if (pMatches.Count > 0 || !string.IsNullOrWhiteSpace(parcel) || district is not null || developer is not null || landuse is not null || unlicensed)
            return JsonRoute("search_parcels", new { query = pMatches.FirstOrDefault()?.Value ?? (district is null ? parcel : null), district, developer, landuse, min_area_m2 = (double?)null, max_area_m2 = (double?)null, min_area_feddan = minimumFeddans, max_area_feddan = (double?)null, license_status = unlicensed ? "unlicensed" : null, is_all_parcels = false });

        return null;
    }

    private static bool IsKnownDistrict(string value) => value is "R7" or "R8" or "CBD" or "Ministries" or "Bin Zayed";

    private static string? ExtractDistrict(string question) =>
        ExtractDistrictOrDevPair(question).FirstOrDefault(IsKnownDistrict);

    private async Task ApplyExplicitMapFocusAsync(OrchestratorRequest request, ToolExecutionResult result, CancellationToken token)
    {
        if (result.Status != "Answered" || result.HighlightFeatureIds is { Length: > 0 }) return;
        var question = FastPathDetector.NormalizeDigits(request.Question);
        var parcels = ParcelHintRegex().Matches(question).Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var districts = ExtractDistrictOrDevPair(question).Where(IsKnownDistrict).ToArray();
        if (parcels.Length == 0 && districts.Length == 0 && request.Parcel is { Length: > 0 } hint && !string.IsNullOrWhiteSpace(hint))
            parcels = [hint.Trim()];
        if (parcels.Length == 0 && districts.Length == 0) return;

        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT p.feature_id AS "Value" FROM catalog.feature_read p JOIN gis.feature_registry r USING(feature_id)
            WHERE p.layer_id='cp_parcel' AND NOT r.archived AND p.shape IS NOT NULL
              AND docs.feature_has_grant(p.feature_id, {request.ActorId}, 'View')
              AND CASE WHEN cardinality({parcels}) > 0 THEN EXISTS (
                  SELECT FROM unnest({parcels}) AS code
                  WHERE catalog.normalize_ar(p.label)=catalog.normalize_ar(code)
              ) ELSE EXISTS (
                  SELECT FROM unnest({districts}) AS district
                  WHERE catalog.normalize_ar(p.district) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('district',district)) || '%'
              ) END
            ORDER BY p.feature_id LIMIT 1000
            """).ToArrayAsync(token);
        if (ids.Length == 0) return;
        var requested = string.Join(" · ", parcels.Length > 0 ? parcels : districts);
        result.HighlightFeatureIds = ids;
        result.HighlightReasonAr = $"تحديد {requested} · {ids.Length} قطعة";
        result.HighlightReasonEn = $"{requested} highlighted · {ids.Length} parcel(s)";
    }

    private static string[] ExtractDistrictOrDevPair(string q)
    {
        var list = new List<string>();
        if (q.Contains("بن زايد", StringComparison.Ordinal) || q.Contains("Bin Zayed", StringComparison.OrdinalIgnoreCase)) list.Add("Bin Zayed");
        if (R7Regex().IsMatch(q) || q.Contains("السابع")) list.Add("R7");
        if (R8Regex().IsMatch(q) || q.Contains("الثامن")) list.Add("R8");
        if (q.Contains("CBD", StringComparison.OrdinalIgnoreCase) || q.Contains("المال")) list.Add("CBD");
        if (q.Contains("الحكومي") || q.Contains("Ministries", StringComparison.OrdinalIgnoreCase)) list.Add("Ministries");
        if (q.Contains("طلعت") || q.Contains("TMG", StringComparison.OrdinalIgnoreCase)) list.Add("طلعت مصطفى");
        if (q.Contains("بالم")) list.Add("بالم هيلز");
        if (q.Contains("إعمار") || q.Contains("اعمار") || q.Contains("Emaar", StringComparison.OrdinalIgnoreCase)) list.Add("إعمار مصر");
        if (q.Contains("سيتي إيدج") || q.Contains("City Edge", StringComparison.OrdinalIgnoreCase)) list.Add("سيتي إيدج");
        return list.Distinct().ToArray();
    }

    private static ToolExecutionResult Clarification(JsonElement arguments)
    {
        var reason = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("reason", out var value)
            ? value.GetString() : null;
        var (arabic, english) = reason switch
        {
            "unsupported_scope" => ("المساعد يقدر يجاوب عن سجلات الأراضي والملفات وعمليات ACUD المتاحة لك.",
                "I can answer questions about the ACUD parcel records, files and workflows available to you."),
            "ambiguous_target" => ("اكتب اسم الملف أو كود القطعة الكامل أو اسم الحي المقصود.",
                "Specify the filename, full parcel code, or district you mean."),
            _ => ("حدد القطعة أو الحي أو الملف اللي عايز أبحث فيه.", "Specify the parcel, district, or file to search.")
        };
        return new ToolExecutionResult { Status = "NoEvidence", ToolName = "clarify_request", SummaryFacts = new { reason },
            AnswerAr = arabic, AnswerEn = english };
    }

    private static FastPathRoute JsonRoute(string name, object args)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(args));
        return new FastPathRoute(name, doc.RootElement.Clone(), "deterministic_fallback");
    }

    [GeneratedRegex(@"\b(?:NAC-(?:[A-Z0-9]+-)?\d{1,3}|R[78]-[A-Z0-9-]+|CBD-[A-Z0-9-]+|CITY-[AB]-\d{1,2}|MU[\s-]?\d{1,3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ParcelHintRegex();
    [GeneratedRegex(@"(?:compare|قارن|مقارنة|مقابل|\bvs\b)", RegexOptions.IgnoreCase)] private static partial Regex CompareRegex();
    private static bool DrawPrevious(string question) =>
        Regex.IsMatch(question, @"(?:ارسمهم|إرسمهم|ارسمها|\b(?:draw|map)\s+(?:them|those parcels)\b)", RegexOptions.IgnoreCase);
    private static bool ReferencesPreviousResults(string question) => DrawPrevious(question)
        || Regex.IsMatch(question, @"(?:بيهم|بهم|عليهم|دول|النتائج|\b(?:them|these parcels|those parcels|these results)\b)", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"(?:\blayout\b|لاي\s*اوت|لاي\s*أوت|خريطة (?:موقف|تصنيف)|قالب|لوحة\s+(?:خريطة|هندسية|مساحية|خرائطية|أفقية|طولية|(?:ال)?قطع[هة]|ل(?:ل)?منطقة|ل(?:ل)?مجموعة|للحي|للقطع|تصنيف)|اسقاط|إسقاط|رسم\s+هندسي)", RegexOptions.IgnoreCase)] private static partial Regex LayoutRegex();
    [GeneratedRegex(@"(?:(?:كل|جميع)\s+(?:ال)?(?:[اأ]راضي|[اأ]رض|قطع)|(?:full|entire)\s+portfolio|all\s+(?:the\s+)?(?:parcels?|lands?))", RegexOptions.IgnoreCase)] private static partial Regex PortfolioScopeRegex();
    [GeneratedRegex(@"(?:(?:ايه|إيه|ما|اعرض|اذكر|قائمة)\s+(?:هي\s+)?(?:المناطق|الأحياء|الاحياء)|(?:what|which|list|show)\s+(?:are\s+)?(?:the\s+)?districts)", RegexOptions.IgnoreCase)] private static partial Regex DistrictListRegex();
    [GeneratedRegex(@"(?:history|timeline|geometry diff|audit trail|(?:سجل|تاريخ)\s+(?:ال)?(?:تعديلات|تغييرات|تحرير|تغيّر)|تعديلات|تغييرات|\bتغيّ?ر\b)", RegexOptions.IgnoreCase)] private static partial Regex HistoryRegex();
    [GeneratedRegex(@"(?:documents?|files?|pdf|cad|dwg|dxf|shapefile|مستند|ملف|عقد|مرفق)", RegexOptions.IgnoreCase)] private static partial Regex DocRegex();
    [GeneratedRegex(@"\b(?:pdf|cad|dwg|dxf|shapefile|gdb|excel|xlsx|csv)\b", RegexOptions.IgnoreCase)] private static partial Regex DocumentFormatRegex();
    [GeneratedRegex(@"(?:سليم[هة]|كامل[هة]|مفيهاش\s+نواقص|بدون\s+نواقص|بلا\s+نواقص|\b(?:clean|no gaps|without gaps|complete parcels)\b)", RegexOptions.IgnoreCase)] private static partial Regex CleanAuditRegex();
    [GeneratedRegex(@"(?:quality|audit|missing|overdue|ينقصها|نواقص|جودة|تدقيق|الفجوات|المتأخرة)", RegexOptions.IgnoreCase)] private static partial Regex AuditRegex();
    [GeneratedRegex(@"(?:dashboard|metrics|kpi|statistics|داشبورد|مؤشرات|نسب الإنجاز|المراجعة المعلقة)", RegexOptions.IgnoreCase)] private static partial Regex MetricsRegex();
    [GeneratedRegex(@"(?:brief|executive|موجز|تنفيذي|ملخص قيادي)", RegexOptions.IgnoreCase)] private static partial Regex BriefRegex();
    [GeneratedRegex(@"(?:excel|xlsx|spreadsheet|table|جميع الأراضي|كل الأراضي|جدول|إكسيل|شيت)", RegexOptions.IgnoreCase)] private static partial Regex TableRegex();
    [GeneratedRegex(@"(?:طلعت|بالم|إعمار|اعمار|حسن علام|ماونتن|سيتي|developer|مطور)", RegexOptions.IgnoreCase)] private static partial Regex DevRegex();
    [GeneratedRegex(@"\bR7\b", RegexOptions.IgnoreCase)] private static partial Regex R7Regex();
    [GeneratedRegex(@"\bR8\b", RegexOptions.IgnoreCase)] private static partial Regex R8Regex();
    [GeneratedRegex(@"(?:above|over|أكبر من|اكثر من|أكثر من)\s*(\d+(?:\.\d+)?)\s*(?:feddans?|فدان)", RegexOptions.IgnoreCase)] private static partial Regex MinimumFeddansRegex();
}
