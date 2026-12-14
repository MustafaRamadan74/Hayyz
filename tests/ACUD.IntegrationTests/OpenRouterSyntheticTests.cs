using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Assistant.Routing;
using ACUD.Api.Assistant.Tools.Common;
using System.Text;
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
    public async Task RoutesNaturalEgyptianArabicAndPreservesTheExactParcelAndAuditScope()
    {
        using var factory = new ProviderHttpFactory();
        var client = new OpenRouterClient(BuildConfiguration(), factory, NullLogger<OpenRouterClient>.Instance);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var route = await client.RouteAsync("وريني إيه الورق الموجود على القطعة NAC-A-02 وقولي فيه إيه", null,
            new ToolExecutionContext { ActorId = Guid.Empty, Language = "ar", ActiveParcelLabel = "NAC-A-21" }, [], null, deadline.Token);
        Assert.True(route.Succeeded, $"The router returned {route.Status}.");
        Assert.Equal("search_documents", route.ToolName);
        Assert.Equal("NAC-A-02", route.Arguments.GetProperty("parcel_id").GetString());
        Assert.True(route.Arguments.GetProperty("read_content").GetBoolean());

        var layout = await client.RouteAsync("اعملي بيهم layout", null, new ToolExecutionContext
        {
            ActorId = Guid.Empty,
            Language = "ar",
            ActiveDistrict = "R7",
            ActiveScopeLabel = "R7 audit: missing land use",
            ActiveFeatureIds = [Guid.NewGuid(), Guid.NewGuid()],
            LastToolName = "run_data_quality_audit"
        }, [], null, deadline.Token);
        Assert.True(layout.Succeeded, $"The router returned {layout.Status}.");
        Assert.Equal("generate_parcel_layout", layout.ToolName);
        Assert.Equal("audit:flagged", layout.Arguments.GetProperty("parcel_id").GetString());
    }

    [SyntheticOpenRouterFact]
    public async Task RoutesLiteralFilenameAlternativesAndReadsAnImageOnlyPdf()
    {
        using var factory = new ProviderHttpFactory();
        var client = new OpenRouterClient(BuildConfiguration(), factory, NullLogger<OpenRouterClient>.Instance);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var route = await client.RouteAsync("طيب والملف اللي اسمه HAMED واللي اسمه HALIM ؟", null,
            new ToolExecutionContext { ActorId = Guid.Empty, Language = "ar" }, [], null, deadline.Token);
        Assert.True(route.Succeeded, $"The router returned {route.Status}.");
        Assert.Equal("search_documents", route.ToolName);
        Assert.Equal(new[] { "HALIM", "HAMED" }, route.Arguments.GetProperty("filename_terms")
            .EnumerateArray().Select(term => term.GetString()!.ToUpperInvariant()).Order().ToArray());

        const string paint = "q 240 0 0 120 35 25 cm /Image Do Q";
        var pixels = string.Concat(Enumerable.Repeat("DC1419192DDC", 20));
        var result = new ToolExecutionResult
        {
            ToolName = "search_documents", Mode = "document_content", AllowDocumentNarration = true,
            SummaryFacts = new { excerpts = new[] { new { id = "E1", file = "334892_2.pdf", Text = "", visual = true } } },
            DocumentMedia = [new("E1", "334892_2.pdf", "application/pdf", AssemblePdf(
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 310 170] /Resources << /XObject << /Image 4 0 R >> >> /Contents 5 0 R >>",
                $"<< /Type /XObject /Subtype /Image /Width 2 /Height 20 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length {pixels.Length + 1} >>\nstream\n{pixels}>\nendstream",
                $"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream"
            ]))]
        };
        var answer = await NarrateDocumentAsync(result,
            "Describe the colors from left to right in the original PDF. Include its exact filename and source citation.", "en");
        Assert.Matches("(?i)red.{0,55}blue", answer);
        Assert.Contains("334892_2.pdf", answer);
        Assert.Contains("[E1]", answer);
        Assert.True(new NumericFactVerifier().VerifyText(answer, result).Passed);
        Assert.True(NumericFactVerifier.UsesRecordedCitations(answer, result));
        Assert.False(NumericFactVerifier.UsesRecordedCitations(answer + " An unverified value is 334892.", result));
    }

    [SyntheticOpenRouterFact]
    public async Task ReadsAnIndependentPdfAndImageFromTheirBinaryPayloads()
    {
        const string image = "iVBORw0KGgoAAAANSUhEUgAAAGQAAAA3CAIAAAB1mnhaAAAAg0lEQVR4nO3QQQkAIAAAMUP4MYT9yxjGGCc4WIKNM9eD1j4PGvmLLFmy8hdZsmTlL7JkycpfZMmSlb/IkiUrf5ElS1b+IkuWrPxFlixZ+YssWbLyF1myZOUvsmTJyl9kyZKVv8iSJSt/kSVLVv4iS5as/EWWLFn5iyxZsvIXWbLm71kXH/ZLRGmC8O0AAAAASUVORK5CYII=";
        var result = new ToolExecutionResult
        {
            ToolName = "search_documents", Mode = "document_content", AllowDocumentNarration = true,
            SummaryFacts = new
            {
                excerpts = new[]
                {
                    new { id = "E1", file = "qa-page.pdf", Text = "", visual = true },
                    new { id = "E2", file = "qa-image.png", Text = "", visual = true }
                }
            },
            DocumentMedia =
            [
                new("E1", "qa-page.pdf", "application/pdf", BuildPdf("Planning meeting moved from Monday to Thursday.")),
                new("E2", "qa-image.png", "image/png", Convert.FromBase64String(image))
            ]
        };
        var answer = await NarrateDocumentAsync(result,
            "On which day will the planning meeting take place in the PDF, and which colors appear from left to right in the image? Cite each source.", "en");
        Assert.Contains("Thursday", answer, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("(?i)red.{0,50}blue", answer);
        Assert.Contains("[E1]", answer);
        Assert.Contains("[E2]", answer);
        Assert.True(new NumericFactVerifier().VerifyText(answer, result).Passed);
        Assert.True(NumericFactVerifier.UsesRecordedCitations(answer, result));
    }

    private static byte[] BuildPdf(string text)
    {
        var contents = $"BT /F1 14 Tf 20 100 Td ({text}) Tj ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 430 150] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {contents.Length} >>\nstream\n{contents}\nendstream"
        ];
        return AssemblePdf(objects);
    }

    private static byte[] AssemblePdf(string[] objects)
    {
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var value in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{value}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Root 1 0 R /Size 6 >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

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
