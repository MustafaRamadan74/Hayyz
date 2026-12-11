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
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        using var factory = new ProviderHttpFactory();
        var client = new OpenRouterClient(config, factory, NullLogger<OpenRouterClient>.Instance);
        Assert.True(client.IsConfigured, "OPENROUTER_API_KEY is required for the explicitly enabled live test.");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var route = await client.RouteAsync("هات بيانات القطعة التجريبية QA-17", null,
            new ToolExecutionContext { ActorId = Guid.Empty }, [], null, deadline.Token);
        Assert.True(route.Succeeded, $"The router returned {route.Status}.");
        Assert.Equal("search_parcels", route.ToolName);
        Assert.Contains("QA-17", route.Arguments.GetProperty("query").GetString()!, StringComparison.OrdinalIgnoreCase);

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

    private sealed class ProviderHttpFactory : IHttpClientFactory, IDisposable
    {
        private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false });
        public HttpClient CreateClient(string name) => client;
        public void Dispose() => client.Dispose();
    }
}
