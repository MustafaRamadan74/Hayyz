using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Assistant.Routing;
using ACUD.Api.Assistant.Tools.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class SyntheticOpenRouterFactAttribute : FactAttribute
{
    public SyntheticOpenRouterFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ACUD_RUN_SYNTHETIC_OPENROUTER") != "1")
            Skip = "Opt in to live OpenRouter with ACUD_RUN_SYNTHETIC_OPENROUTER=1 and an environment secret.";
    }
}

public sealed class OpenRouterSyntheticTests
{
    [SyntheticOpenRouterFact]
    public async Task UsesTheApplicationToolCatalogAndStreamsVerifiedArabicEvidence()
    {
        var config = BuildConfiguration();
        using var factory = new ProviderHttpFactory();
        var client = new OpenRouterClient(config, factory, NullLogger<OpenRouterClient>.Instance);
        Assert.True(client.IsConfigured, "OPENROUTER_API_KEY is required for the explicitly enabled live test.");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var route = await client.RouteAsync("Can you determine whether parcel code QA-GMN-999 is registered in the inventory?", null,
            new ToolExecutionContext { ActorId = Guid.Empty }, [], null, deadline.Token);
        Assert.True(route.Succeeded, $"The router returned {route.Status}.");
        Assert.Equal("search_parcels", route.ToolName);
        Assert.Contains("QA-GMN-999", route.Arguments.GetProperty("query").GetString()!, StringComparison.OrdinalIgnoreCase);

        var evidence = new ToolExecutionResult
        {
            ToolName = "search_parcels",
            SummaryFacts = new { totalParcels = 17, licensedParcels = 9 },
            AnswerAr = "تضم العينة 17 قطعة، منها 9 قطع مرخصة."
        };
        var chunks = new List<NarrativeStreamChunk>();
        await foreach (var chunk in client.StreamNarrateAsync(
            "لخص أعداد القطع والتراخيص في العينة الاصطناعية فقط، واكتب القيم بالأرقام.", evidence, "ar", deadline.Token))
            chunks.Add(chunk);
        Assert.True(chunks.LastOrDefault()?.Completed, "OpenRouter did not finish the narrative stream.");
        var answer = string.Concat(chunks.Select(chunk => chunk.Delta));
        var check = new NumericFactVerifier().VerifyText(answer, evidence);
        Assert.True(check.Passed);
        Assert.Equal([9d, 17d], check.ExtractedTextNumbers.Distinct().Order().ToArray());
    }

    [SyntheticOpenRouterFact]
    public async Task GeminiExplainsTwoDocumentRequirementsInArabicWithoutMixingValues()
    {
        var result = DocumentFixture();
        var answer = await NarrateDocumentAsync(result,
            "حلل الملف التجريبي وحدد مدة المراجعة ومدة التسليم كل واحدة بالأيام، واذكر اسم الملف.");
        Assert.Matches(@"[\u0600-\u06FF]", answer);
        Assert.Contains("qa-handover.pdf", answer, StringComparison.OrdinalIgnoreCase);
        var checkedAnswer = new NumericFactVerifier().VerifyText(answer, result);
        Assert.True(checkedAnswer.Passed);
        Assert.Equal([8d, 23d], checkedAnswer.ExtractedTextNumbers.Distinct().Order().ToArray());
        Assert.Matches(@"المراجعة.{0,28}(?:8|٨)", answer);
        Assert.Matches(@"التسليم.{0,28}(?:23|٢٣)", answer);
        Assert.True(NumericFactVerifier.UsesRecordedCitations(answer, result));
    }

    [SyntheticOpenRouterFact]
    public async Task GeminiReportsWhenAnAskedForFileFieldIsMissing()
    {
        var result = DocumentFixture();
        var answer = await NarrateDocumentAsync(result,
            "What is the licence identifier in qa-handover.pdf? If the evidence lacks it, explicitly say it is not stated.", "en");
        Assert.Matches(@"(?i)(not (?:stated|specified|provided|included|mentioned|recorded)|does not (?:state|specify|provide|include|mention)|no licen[cs]e)", answer);
        Assert.Empty(new NumericFactVerifier().VerifyText(answer, result).ExtractedTextNumbers);
        Assert.True(NumericFactVerifier.UsesRecordedCitations(answer, result));
    }

    private static ToolExecutionResult DocumentFixture() => new()
    {
        ToolName = "search_documents", Mode = "document_content", AllowDocumentNarration = true,
        SummaryFacts = new
        {
            excerpts = new[]
            {
                new { id = "E1", file = "qa-handover.pdf", Location = "Page one", Text = "Review period: 8 days. Handover period: 23 days." }
            }
        },
        AnswerAr = "ملف qa-handover.pdf يذكر مدة مراجعة 8 أيام ومدة تسليم 23 يومًا.",
        AnswerEn = "The evidence from qa-handover.pdf does not state a licence identifier."
    };

    private static async Task<string> NarrateDocumentAsync(ToolExecutionResult result, string question, string language = "ar")
    {
        var config = BuildConfiguration();
        using var factory = new ProviderHttpFactory();
        var client = new OpenRouterClient(config, factory, NullLogger<OpenRouterClient>.Instance);
        Assert.Equal(Environment.GetEnvironmentVariable("ACUD_SYNTHETIC_MODEL") ?? "~google/gemini-hydrogen-latest", client.Model);
        Assert.True(client.IsConfigured, "OPENROUTER_API_KEY is required for the explicitly enabled live test.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var chunks = new List<NarrativeStreamChunk>();
        await foreach (var chunk in client.StreamNarrateAsync(question, result, language, deadline.Token)) chunks.Add(chunk);
        Assert.True(chunks.LastOrDefault()?.Completed, "OpenRouter did not finish the narrative stream.");
        return string.Concat(chunks.Select(chunk => chunk.Delta));
    }

    private static IConfiguration BuildConfiguration()
    {
        var model = Environment.GetEnvironmentVariable("ACUD_SYNTHETIC_MODEL");
        var values = new Dictionary<string, string?>();
        if (!string.IsNullOrWhiteSpace(model)) values["ACUD:Assistant:Model"] = model;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class ProviderHttpFactory : IHttpClientFactory, IDisposable
    {
        private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false });
        public HttpClient CreateClient(string name) => client;
        public void Dispose() => client.Dispose();
    }
}
