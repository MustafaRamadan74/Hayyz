using System.Net.Http.Json;
using System.Text.Json;
using ACUD.Api.Assistant.Exporting;
using ACUD.Api.Assistant.Layouts;
using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Assistant.Routing;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Assistant.Tools.Implementations;
using ACUD.Api.Optimization.Services;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class LiveMasterPlanFactAttribute : FactAttribute
{
    public LiveMasterPlanFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(LiveEnvHelper.ResolveConnection()))
            Skip = "Set ACUD_LIVE_TEST_CONNECTION to an isolated synthetic fixture database to execute this suite.";
    }
}

public sealed class LiveMasterPlanTheoryAttribute : TheoryAttribute
{
    public LiveMasterPlanTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(LiveEnvHelper.ResolveConnection()))
            Skip = "Set ACUD_LIVE_TEST_CONNECTION to execute live +50 Golden Evaluation suite.";
    }
}

internal static class LiveEnvHelper
{
    public static string? ResolveConnection() => Environment.GetEnvironmentVariable("ACUD_LIVE_TEST_CONNECTION");

    public static string? ResolveOpenRouterKey()
    {
        return Environment.GetEnvironmentVariable("OPENROUTER_API_KEY")?.Trim();
    }

    public static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "ACUD.sln"))) return dir;
            var parent = Directory.GetParent(dir)?.FullName;
            if (parent is null) break;
            dir = parent;
        }
        return Directory.GetCurrentDirectory();
    }
}

public sealed class AssistantAndOrLiveEvalTests
{
    private static ServiceProvider BuildProvider(string conn, string? openRouterKey, string orOrigin)
    {
        var cfgDict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:ACUD"] = conn,
            ["ACUD:OrEngine:Origin"] = orOrigin,
            ["ACUD:Assistant:Model"] = "openai/gpt-4o-mini",
            ["ACUD:Assistant:ApiKey"] = openRouterKey ?? "",
            ["OPENROUTER_API_KEY"] = openRouterKey ?? ""
        };
        IConfiguration cfg = new ConfigurationBuilder().AddInMemoryCollection(cfgDict).Build();

        var services = new ServiceCollection();
        services.AddSingleton(cfg);
        services.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));
        services.AddDbContext<ACUDDbContext>(o => o.UseNpgsql(conn, p => p.UseNetTopologySuite()));
        services.AddHttpClient("openrouter", c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient("or-engine", c =>
        {
            c.BaseAddress = new Uri(orOrigin, UriKind.Absolute);
            c.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddHttpClient("parcel-pdf", c => c.Timeout = TimeSpan.FromSeconds(30));

        services.AddScoped<SessionContextBuilder>();
        services.AddSingleton<FastPathDetector>();
        services.AddSingleton<NumericFactVerifier>();
        services.AddSingleton<OpenRouterClient>();
        services.AddSingleton<StreamingExcelExporter>();
        services.AddScoped<UsageTelemetryService>();
        services.AddScoped<ExportTokenManager>();
        services.AddScoped<SvgMapBuilder>();
        services.AddScoped<OrEngineClient>();
        services.AddScoped<IAssistantTool, SearchParcelsTool>();
        services.AddScoped<IAssistantTool, SearchDocumentsTool>();
        services.AddScoped<IAssistantTool, GetDashboardMetricsTool>();
        services.AddScoped<IAssistantTool, GenerateParcelLayoutTool>();
        services.AddScoped<IAssistantTool, CompareEntitiesTool>();
        services.AddScoped<IAssistantTool, QueryFilteredTableTool>();
        services.AddScoped<IAssistantTool, GetParcelHistoryTool>();
        services.AddScoped<IAssistantTool, RunDataQualityAuditTool>();
        services.AddScoped<IAssistantTool, GenerateExecutiveBriefTool>();
        services.AddScoped<IAssistantTool, OptimizeLandPortfolioTool>();
        services.AddScoped<AssistantOrchestrator>();
        return services.BuildServiceProvider();
    }

    private static async Task<Guid> GetUserIdAsync(ACUDDbContext db, string userName) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM auth.users WHERE "UserName" = {userName} LIMIT 1
            """).SingleAsync();

    [LiveMasterPlanFact]
    public async Task SessionPersistenceIsolationPronounAndRollingSummaryWorkEndToEnd()
    {
        var conn = LiveEnvHelper.ResolveConnection()!;
        var orOrigin = Environment.GetEnvironmentVariable("ACUD_OR_ENGINE_ORIGIN") ?? "http://127.0.0.1:8092";
        await using var sp = BuildProvider(conn, null, orOrigin);
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<AssistantOrchestrator>();
        var sessionBuilder = scope.ServiceProvider.GetRequiredService<SessionContextBuilder>();

        var boardId = await GetUserIdAsync(db, "board01");
        var clerkId = await GetUserIdAsync(db, "clerk01");

        // Turn 1: Query NAC-A-01 (fast path)
        var r1 = await orchestrator.ExecuteAsync(
            new OrchestratorRequest(boardId, "NAC-A-01", "NAC-A-01", null, null, "ar", null),
            CancellationToken.None);
        Assert.True(r1.VerifierPassed);
        Assert.Equal("search_parcels", r1.Result.ToolName);
        Assert.Contains("NAC-A-01", r1.Result.ContextParcelLabel ?? "");

        // Cross-user isolation: clerk01 MUST NOT read board01 session
        var stolen = await sessionBuilder.GetSessionDetailAsync(r1.SessionId, clerkId, CancellationToken.None);
        Assert.Null(stolen);

        // Turn 2: Pronoun follow-up in same session ("ملفاتها ومستنداتها") without repeating parcel code
        var r2 = await orchestrator.ExecuteAsync(
            new OrchestratorRequest(boardId, "هات ملفاتها ومستنداتها", null, null, r1.SessionId, "ar", null),
            CancellationToken.None);
        Assert.Equal(r1.SessionId, r2.SessionId);
        Assert.Equal("search_documents", r2.Result.ToolName);
        Assert.True(r2.VerifierPassed);

        // Persist additional turns to verify 3-Tier Rolling Summary activation (>10 exchanges = >20 messages)
        for (int i = 0; i < 10; i++)
        {
            await sessionBuilder.SaveTurnAsync(
                (await db.AssistantSessions.SingleAsync(s => s.SessionId == r1.SessionId)),
                $"Follow-up question {i + 3}",
                "Verified response.",
                r1.Result,
                null,
                "{}",
                CancellationToken.None);
        }

        var detail = await sessionBuilder.GetSessionDetailAsync(r1.SessionId, boardId, CancellationToken.None);
        Assert.NotNull(detail);
        Assert.True(detail!.Session.MessageCount >= 22);

        var rollingSummary = await db.AssistantSessions
            .Where(s => s.SessionId == r1.SessionId)
            .Select(s => s.RollingSummary)
            .SingleAsync();
        Assert.False(string.IsNullOrWhiteSpace(rollingSummary));
        Assert.True(rollingSummary!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 150);

        // Clean up test session
        await sessionBuilder.PatchSessionAsync(r1.SessionId, boardId, null, null, true, CancellationToken.None);
    }

    [LiveMasterPlanFact]
    public async Task AllTenToolsPlusOverlayRendererAuditAndHistoryGatingDeliverRealValue()
    {
        var conn = LiveEnvHelper.ResolveConnection()!;
        var orOrigin = Environment.GetEnvironmentVariable("ACUD_OR_ENGINE_ORIGIN") ?? "http://127.0.0.1:8092";
        await using var sp = BuildProvider(conn, null, orOrigin);
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<AssistantOrchestrator>();
        var verifier = scope.ServiceProvider.GetRequiredService<NumericFactVerifier>();

        var boardId = await GetUserIdAsync(db, "board01");
        var reviewerId = await GetUserIdAsync(db, "reviewer01");

        // 1. Compare TMG vs Palm Hills vs Unregistered Entity -> check 4200.8335 Feddan conversion + unregistered warning
        var cmpResp = await orchestrator.ExecuteAsync(
            new OrchestratorRequest(boardId, "قارن بين طلعت مصطفى وشركة وهمية غير مسجلة", null, null, null, "ar", null),
            CancellationToken.None);
        // Trigger direct tool compare for deterministic check with known inputs
        var cmpTool = scope.ServiceProvider.GetRequiredService<IEnumerable<IAssistantTool>>()
            .OfType<CompareEntitiesTool>().Single();
        var cmpArgs = JsonSerializer.Deserialize<JsonElement>("""{"entity_type":"developer","entity_ids":["TMG","شركة وهمية غير مسجلة"]}""");
        var cmpRes = await cmpTool.ExecuteAsync(boardId, cmpArgs, new ToolExecutionContext { ActorId = boardId, Language = "ar", RawQuestion = "" }, CancellationToken.None);
        Assert.NotNull(cmpRes.Comparison);
        Assert.Equal(4200.8335, cmpRes.Comparison!.FeddanFactor);
        Assert.Contains(cmpRes.Comparison.Items, x => x.RegisteredInSystem && x.ParcelCount > 0);
        Assert.Contains(cmpRes.Comparison.Items, x => !x.RegisteredInSystem);
        Assert.True(verifier.VerifyText(cmpRes.AnswerAr, cmpRes).Passed);

        // 2. Category-Aware Audit: untransacted-only filter should NEVER fire transacted missing-developer false alarms
        var auditTool = scope.ServiceProvider.GetRequiredService<IEnumerable<IAssistantTool>>()
            .OfType<RunDataQualityAuditTool>().Single();
        var untArgs = JsonSerializer.Deserialize<JsonElement>("""{"district":null,"category":"untransacted","threshold_days":7}""");
        var untAudit = await auditTool.ExecuteAsync(boardId, untArgs, new ToolExecutionContext { ActorId = boardId, Language = "en", RawQuestion = "" }, CancellationToken.None);
        Assert.NotNull(untAudit.QualityAudit);
        Assert.Equal(0, untAudit.QualityAudit!.GapCounts["transactedMissingDeveloper"]);
        Assert.Equal(0, untAudit.QualityAudit.GapCounts["transactedMissingDocs"]);

        // 3. Layout Generation & Template Overlay (Zero AI image hallucination + ST_AsSVG EPSG:22992 + mask rects)
        var layoutTool = scope.ServiceProvider.GetRequiredService<IEnumerable<IAssistantTool>>()
            .OfType<GenerateParcelLayoutTool>().Single();
        var layArgs = JsonSerializer.Deserialize<JsonElement>("""{"parcel_id":"NAC-A-01","template_name":"Portrait","format":"svg"}""");
        var layRes = await layoutTool.ExecuteAsync(boardId, layArgs, new ToolExecutionContext { ActorId = boardId, Language = "ar", RawQuestion = "portrait" }, CancellationToken.None);
        Assert.NotNull(layRes.Layout);
        Assert.Contains("<svg", layRes.Layout!.SvgMarkup);
        Assert.Contains("<path", layRes.Layout.SvgMarkup);
        Assert.Contains("<rect", layRes.Layout.SvgMarkup); // background mask rects

        // 4. Parcel History + Draft Gating (reviewer01 can request drafts safely without error)
        var histTool = scope.ServiceProvider.GetRequiredService<IEnumerable<IAssistantTool>>()
            .OfType<GetParcelHistoryTool>().Single();
        var histArgs = JsonSerializer.Deserialize<JsonElement>("""{"parcel_id":"NAC-A-01","include_drafts":true}""");
        var histRes = await histTool.ExecuteAsync(reviewerId, histArgs, new ToolExecutionContext { ActorId = reviewerId, Language = "en", RawQuestion = "" }, CancellationToken.None);
        Assert.Equal("Answered", histRes.Status);
        Assert.True(verifier.VerifyText(histRes.AnswerEn, histRes).Passed);

        // 5. Filtered Table + Export Token Creation & Server Pagination
        var tblTool = scope.ServiceProvider.GetRequiredService<IEnumerable<IAssistantTool>>()
            .OfType<QueryFilteredTableTool>().Single();
        var tblRes = await tblTool.ExecuteAsync(boardId, JsonSerializer.Deserialize<JsonElement>("{}"), new ToolExecutionContext { ActorId = boardId, Language = "ar", RawQuestion = "all" }, CancellationToken.None);
        Assert.NotNull(tblRes.ExportToken);
        Assert.NotNull(tblRes.Table);
        Assert.True(tblRes.Table!.TotalRows >= 40);
        Assert.True(verifier.VerifyText(tblRes.AnswerAr, tblRes).Passed);

        // 6. Executive Brief
        var briefTool = scope.ServiceProvider.GetRequiredService<IEnumerable<IAssistantTool>>()
            .OfType<GenerateExecutiveBriefTool>().Single();
        var briefRes = await briefTool.ExecuteAsync(boardId, JsonSerializer.Deserialize<JsonElement>("""{"level":"portfolio","language":"ar"}"""), new ToolExecutionContext { ActorId = boardId, Language = "ar", RawQuestion = "" }, CancellationToken.None);
        Assert.Equal("Answered", briefRes.Status);
        Assert.True(verifier.VerifyText(briefRes.AnswerAr, briefRes).Passed);
    }

    [LiveMasterPlanFact]
    public async Task LiveOpenRouterGpt4oMiniRoutesAccuratelyAndPassesHallucinationGuard()
    {
        var conn = LiveEnvHelper.ResolveConnection()!;
        var openRouterKey = LiveEnvHelper.ResolveOpenRouterKey();
        Assert.False(string.IsNullOrWhiteSpace(openRouterKey), "Set OPENROUTER_API_KEY for the isolated synthetic live LLM fixture.");

        var orOrigin = Environment.GetEnvironmentVariable("ACUD_OR_ENGINE_ORIGIN") ?? "http://127.0.0.1:8092";
        await using var sp = BuildProvider(conn, openRouterKey, orOrigin);
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<AssistantOrchestrator>();
        var boardId = await GetUserIdAsync(db, "board01");

        var prompts = new (string Q, string ExpectedTool, string Lang)[]
        {
            ("ممكن تقارنلي بين الحي السابع والحي الثامن في العاصمة الإدارية؟", "compare_entities", "ar"),
            ("اعمل فحص جودة البيانات للقطع التي تم التصرف فيها واكشف النواقص", "run_data_quality_audit", "ar"),
            ("عايز أشوف ملخص مؤشرات المحفظة وعدد طلبات المراجعة الحالية", "get_dashboard_metrics", "ar"),
            ("Generate an architectural parcel layout sheet for NAC-A-02 please", "generate_parcel_layout", "en"),
        };

        Guid? sessionId = null;
        int liveLlmHits = 0;
        foreach (var (q, expectedTool, lang) in prompts)
        {
            var resp = await orchestrator.ExecuteAsync(
                new OrchestratorRequest(boardId, q, null, null, sessionId, lang, null),
                CancellationToken.None);
            sessionId = resp.SessionId;
            Assert.Equal("Answered", resp.Result.Status);
            Assert.Equal(expectedTool, resp.Result.ToolName);
            Assert.True(resp.VerifierPassed, $"Hallucination guard failed on prompt '{q}': {resp.FinalNarrative}");
            if (!resp.FastPath && resp.Provider.Contains("OpenRouter", StringComparison.OrdinalIgnoreCase))
            {
                liveLlmHits++;
                Assert.True(resp.PromptTokens > 0);
            }
        }
        Assert.True(liveLlmHits >= 2, $"Expected real OpenRouter completions, got {liveLlmHits}");
    }

    [LiveMasterPlanFact]
    public async Task LiveOrToolsEngineEnforcesSeparationAndReportsAnyCoverageRelaxation()
    {
        var conn = LiveEnvHelper.ResolveConnection()!;
        var orOrigin = Environment.GetEnvironmentVariable("ACUD_OR_ENGINE_ORIGIN") ?? "http://127.0.0.1:8092";

        using var healthHttp = new HttpClient { BaseAddress = new Uri(orOrigin), Timeout = TimeSpan.FromSeconds(4) };
        var health = await healthHttp.GetAsync("/health");
        health.EnsureSuccessStatusCode();

        await using var sp = BuildProvider(conn, null, orOrigin);
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
        var orClient = scope.ServiceProvider.GetRequiredService<OrEngineClient>();
        var boardId = await GetUserIdAsync(db, "board01");

        // 1. Standard realistic run on live 51 NAC parcels
        var plan = await orClient.OptimizeAsync(boardId, new OrSolveParams(
            District: null,
            WRisk: 0.40,
            WRelease: 0.35,
            WService: 0.25,
            MaxTrackingCapacity: 8,
            AntiCannibalizationDist: 100.0,
            ServiceRadiusMetres: 800.0,
            MinServiceCoverageRatio: 0.0), CancellationToken.None);

        Assert.Contains(plan.Status, new[] { "OPTIMAL", "FEASIBLE" });
        Assert.Equal("HIGHS", plan.SolverBackend);
        Assert.True(plan.Summary.TrackedCount <= 8);
        Assert.True(plan.Assignments.Length >= 40);
        Assert.All(plan.Assignments.Where(a => a.Action != "hold"), a => Assert.False(string.IsNullOrWhiteSpace(a.WhySelectedAr)));

        // Measure separation through the same restricted read surface used by the API.
        var releasedIds = plan.Assignments.Where(a => a.Action == "release").Select(a => a.FeatureId).ToArray();
        if (releasedIds.Length >= 2)
        {
            var minDist = await db.Database.SqlQuery<double?>($"""
                SELECT min(public.ST_Distance(public.ST_Centroid(a.shape), public.ST_Centroid(b.shape))) AS "Value"
                FROM catalog.feature_read a
                JOIN catalog.feature_read b ON a.feature_id < b.feature_id
                WHERE a.layer_id = 'cp_parcel' AND b.layer_id = 'cp_parcel'
                  AND a.feature_id = ANY({releasedIds}) AND b.feature_id = ANY({releasedIds})
                """).SingleAsync();
            Assert.True(minDist is null || minDist.Value >= 99.5, $"Anti-cannibalization violated! Min pair dist={minDist}");
        }

        // City50's actual geometry determines whether the high coverage target needs relaxation.
        var relaxedPlan = await orClient.OptimizeAsync(boardId, new OrSolveParams(
            District: null,
            WRisk: 0.1,
            WRelease: 0.1,
            WService: 0.8,
            MaxTrackingCapacity: 5,
            AntiCannibalizationDist: 500.0,
            ServiceRadiusMetres: 50.0,
            MinServiceCoverageRatio: 0.99), CancellationToken.None);

        Assert.Contains(relaxedPlan.Status, new[] { "OPTIMAL", "FEASIBLE" });
        if (relaxedPlan.Summary.ClustersCoveredCount < Math.Ceiling(0.99 * relaxedPlan.Summary.ClustersTotalCount))
            Assert.Contains("service_coverage_relaxed", relaxedPlan.RelaxedConstraints);
    }

    public static IEnumerable<object[]> GoldenEvalCases()
    {
        // +50 Multilingual Deterministic Eval Matrix (MSA Arabic, Egyptian Dialect, English, Eastern Digits, Missing Entity, FastPath)
        var cases = new (string Query, string Lang, string ExpectedTool, bool AllowChooseParcel)[]
        {
            ("NAC-A-01", "ar", "search_parcels", false),
            ("NAC-A-٠٢", "ar", "search_parcels", false),
            ("قطعة NAC-B-01", "ar", "search_parcels", false),
            ("اعرض كل القطع في الحي السابع", "ar", "search_parcels", false),
            ("الأراضي غير المرخصة المملوكة لطلعت مصطفى", "ar", "search_parcels", false),
            ("parcels in R7 above 2 feddans", "en", "search_parcels", false),
            ("ابحث عن قطع تجاري", "ar", "search_parcels", false),
            ("أراضي المرافق والخدمات", "ar", "search_parcels", false),
            ("اعرض قطعة R8", "ar", "search_parcels", false),
            ("NAC-NONEXISTENT-999", "ar", "search_parcels", false),

            ("هات كل قطع المحفظة", "ar", "query_filtered_table", false),
            ("list all parcels", "en", "query_filtered_table", false),
            ("جدول جميع الأراضي بالمساحة", "ar", "query_filtered_table", false),
            ("export parcels spreadsheet", "en", "query_filtered_table", false),
            ("شيت إكسيل بكل القطع المتصرف فيها", "ar", "query_filtered_table", false),

            ("عايز مؤشرات الداشبورد", "ar", "get_dashboard_metrics", false),
            ("dashboard summary kpis", "en", "get_dashboard_metrics", false),
            ("إجمالي الأراضي ونسب الإنجاز", "ar", "get_dashboard_metrics", false),
            ("كم عدد طلبات المراجعة المعلقة", "ar", "get_dashboard_metrics", false),
            ("executive portfolio statistics", "en", "get_dashboard_metrics", false),

            ("هات ملفات NAC-A-01", "ar", "search_documents", false),
            ("مستندات وعقود NAC-A-02 المعتمدة", "ar", "search_documents", false),
            ("search cad dwg shapefile in archive", "en", "search_documents", false),
            ("دور على ملفات PDF في الأرشيف", "ar", "search_documents", false),
            ("find documents for parcel NAC-A-03", "en", "search_documents", false),

            ("اعمل لوحة هندسية للقطعة NAC-A-01", "ar", "generate_parcel_layout", false),
            ("صمم Layout أفقي للقطعة NAC-A-02", "ar", "generate_parcel_layout", false),
            ("generate print layout sheet for NAC-A-03", "en", "generate_parcel_layout", false),
            ("اسقط قطعة NAC-A-04 على القالب الرسمي", "ar", "generate_parcel_layout", false),
            ("اطبع لوحة قطعة NAC-A-05", "ar", "generate_parcel_layout", false),

            ("قارن بين الحي السابع والحي الثامن", "ar", "compare_entities", false),
            ("compare R7 and CBD", "en", "compare_entities", false),
            ("قارن بين طلعت مصطفى وبالم هيلز", "ar", "compare_entities", false),
            ("مقارنة بين NAC-A-01 و NAC-A-02", "ar", "compare_entities", false),
            ("compare TMG and City Edge developers", "en", "compare_entities", false),

            ("تاريخ تعديلات القطعة NAC-A-01", "ar", "get_parcel_history", false),
            ("audit trail and geometry diff for NAC-A-02", "en", "get_parcel_history", false),
            ("سجل التغييرات على الحدود لـ NAC-A-03", "ar", "get_parcel_history", false),
            ("show timeline of parcel NAC-A-04", "en", "get_parcel_history", false),
            ("ماذا تغير في مساحة القطعة NAC-A-05؟", "ar", "get_parcel_history", false),

            ("فحص جودة البيانات ونواقص القطع", "ar", "run_data_quality_audit", false),
            ("run data quality audit for transacted lands", "en", "run_data_quality_audit", false),
            ("اكشف القطع التي ينقصها مستندات أو تراخيص", "ar", "run_data_quality_audit", false),
            ("تفتيش الفجوات والمهام المتأخرة", "ar", "run_data_quality_audit", false),
            ("check missing attributes and overdue items", "en", "run_data_quality_audit", false),

            ("اكتب موجز تنفيذي لمجلس الإدارة عن المحفظة", "ar", "generate_executive_brief", false),
            ("generate executive brief report for board", "en", "generate_executive_brief", false),
            ("ملخص قيادي للمحفظة العقارية", "ar", "generate_executive_brief", false),

            ("شغل محرك التحسين OR لطرح الأراضي والمتابعة", "ar", "optimize_land_portfolio", false),
            ("optimize land portfolio with MILP and service coverage", "en", "optimize_land_portfolio", false),
            ("اقترح خطة المتابعة والطرح المثلى بدون تزاحم", "ar", "optimize_land_portfolio", false),
            ("ما هي القطع المثلى للطرح وتغطية الخدمات؟", "ar", "optimize_land_portfolio", false),
        };

        foreach (var c in cases)
            yield return [c.Query, c.Lang, c.ExpectedTool, c.AllowChooseParcel];
    }

    [LiveMasterPlanTheory]
    [MemberData(nameof(GoldenEvalCases))]
    public async Task GoldenEvalSuitePassesFiftyTwoBilingualCases(
        string query, string lang, string expectedTool, bool allowChooseParcel)
    {
        var conn = LiveEnvHelper.ResolveConnection()!;
        var openRouterKey = LiveEnvHelper.ResolveOpenRouterKey();
        var orOrigin = Environment.GetEnvironmentVariable("ACUD_OR_ENGINE_ORIGIN") ?? "http://127.0.0.1:8092";
        await using var sp = BuildProvider(conn, openRouterKey, orOrigin);
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<AssistantOrchestrator>();
        var boardId = await GetUserIdAsync(db, "board01");

        var resp = await orchestrator.ExecuteAsync(
            new OrchestratorRequest(boardId, query, null, null, null, lang, null),
            CancellationToken.None);

        var postCheck = new NumericFactVerifier().VerifyText(resp.FinalNarrative, resp.Result);
        Assert.True(resp.VerifierPassed && postCheck.Passed,
            $"Hallucination guard failed on Golden Case '{query}': violations=[{string.Join(", ", postCheck.Violations)}] narrative={resp.FinalNarrative}");
        Assert.NotEqual("error", resp.Result.Status);
        if (!allowChooseParcel && resp.Result.Status == "Answered")
        {
            Assert.NotNull(resp.Result.ToolName);
        }
        Assert.Equal(expectedTool, resp.Result.ToolName);
    }
}
