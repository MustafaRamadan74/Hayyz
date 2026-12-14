using System.Net;
using System.Text;
using System.Text.Json;
using ACUD.Api.Assistant.Routing;
using ACUD.Api.Assistant.Tools.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class OpenRouterStreamTests
{
    private const string Delta = "data: {\"choices\":[{\"delta\":{\"content\":\"17 parcels.\"}}]}\n\n";

    [Theory]
    [InlineData("data: [DONE]\n\n", true)]
    [InlineData("", false)]
    [InlineData("data: {\"error\":{\"message\":\"provider error\"},\"choices\":[]}\n\ndata: [DONE]\n\n", false)]
    [InlineData("data: {\"choices\":[{\"finish_reason\":\"length\"}]}\n\ndata: [DONE]\n\n", false)]
    public async Task RequiresAnUninterruptedExplicitStreamTerminator(string suffix, bool completed)
    {
        using var transport = new StaticStreamTransport(": keepalive\n\n" + Delta + suffix);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ACUD:Assistant:ApiKey"] = "test-only" }).Build();
        var client = new OpenRouterClient(config, transport, NullLogger<OpenRouterClient>.Instance);
        var chunks = new List<NarrativeStreamChunk>();
        await foreach (var chunk in client.StreamNarrateAsync("Synthetic QA", new ToolExecutionResult
        {
            ToolName = "search_parcels",
            SummaryFacts = new { parcelCount = 17 }
        }, "en", CancellationToken.None))
            chunks.Add(chunk);

        Assert.Equal("17 parcels.", Assert.Single(chunks, chunk => chunk.Delta is not null).Delta);
        Assert.Equal(completed, chunks.Any(chunk => chunk.Completed));
    }

    [Fact]
    public async Task SendsBinaryPartsOnlyOnTheMultimodalAttempt()
    {
        using var transport = new StaticStreamTransport(Delta + "data: [DONE]\n\n");
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ACUD:Assistant:ApiKey"] = "test-only" }).Build();
        var client = new OpenRouterClient(config, transport, NullLogger<OpenRouterClient>.Instance);
        var evidence = new ToolExecutionResult
        {
            ToolName = "search_documents", Mode = "document_content",
            SummaryFacts = new { excerpts = new[] { new { id = "E1", Text = "First and last workbook rows." } } },
            DocumentMedia = [new("E1", "original.pdf", "application/pdf", [65]), new("E2", "original.png", "image/png", [66])]
        };
        await foreach (var _ in client.StreamNarrateAsync("Read the evidence.", evidence, "en", CancellationToken.None)) { }
        using var first = JsonDocument.Parse(transport.Body!);
        var content = first.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal("data:application/pdf;base64,QQ==", content[2].GetProperty("file").GetProperty("file_data").GetString());
        Assert.Equal("original.pdf", content[2].GetProperty("file").GetProperty("filename").GetString());
        Assert.Equal("data:image/png;base64,Qg==", content[4].GetProperty("image_url").GetProperty("url").GetString());

        await foreach (var _ in client.StreamNarrateAsync("Read the evidence.", evidence, "en", CancellationToken.None, includeMedia: false)) { }
        using var retry = JsonDocument.Parse(transport.Body!);
        var text = retry.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        using var userRequest = JsonDocument.Parse(text);
        Assert.False(userRequest.RootElement.GetProperty("visualAttachmentsAvailable").GetBoolean());
        Assert.Contains("First and last workbook rows.", text);
        Assert.DoesNotContain("data:", text);
        Assert.False(JsonSerializer.SerializeToElement(evidence).TryGetProperty("DocumentMedia", out _));
    }

    [Theory]
    [InlineData("{\"entity_type\":\"parcel\",\"entity_ids\":[\"QA-1\",\"QA-2\"]}", true)]
    [InlineData("{\"entity_type\":\"parcel\",\"entity_ids\":[3]}", false)]
    [InlineData("{\"entity_type\":\"unregistered\",\"entity_ids\":[]}", false)]
    [InlineData("{\"entity_type\":\"parcel\"}", false)]
    [InlineData("{\"entity_type\":\"parcel\",\"entity_ids\":[],\"extra\":true}", false)]
    [InlineData("{\"entity_type\":\"parcel\",\"entity_type\":\"district\",\"entity_ids\":[]}", false)]
    public void ValidatesTheLocalToolContract(string json, bool expected)
    {
        using var arguments = JsonDocument.Parse(json);
        Assert.Equal(expected, ToolDefinitionRegistry.AcceptsArguments("compare_entities", arguments.RootElement));
    }

    [Theory]
    [InlineData("search_documents", "{\"query\":\"allocation.pdf\",\"parcel_id\":\"NAC-A-01\",\"file_type\":\"pdf\",\"include_unapproved\":false,\"read_content\":true,\"filename_terms\":[\"allocation.pdf\"]}", true)]
    [InlineData("generate_parcel_layout", "{\"parcel_id\":\"district:CBD\",\"format\":\"pdf\",\"template_name\":null,\"by_area\":true}", true)]
    [InlineData("clarify_request", "{\"reason\":\"unsupported_scope\"}", true)]
    [InlineData("clarify_request", "{\"reason\":\"execute_sql\"}", false)]
    [InlineData("generate_parcel_layout", "{\"parcel_id\":\"portfolio:all\",\"format\":\"pdf\",\"template_name\":null,\"by_area\":\"true\"}", false)]
    public void VerifiesCurrentScopeAndIntentParameters(string tool, string json, bool expected)
    {
        using var arguments = JsonDocument.Parse(json);
        Assert.Equal(expected, ToolDefinitionRegistry.AcceptsArguments(tool, arguments.RootElement));
    }

    private sealed class StaticStreamTransport(string body) : HttpMessageHandler, IHttpClientFactory
    {
        public string? Body { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/event-stream")
            };
        }
    }
}
