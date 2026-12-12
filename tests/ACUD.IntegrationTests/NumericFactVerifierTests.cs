using System.Text;
using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Controllers;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class NumericFactVerifierTests
{
    private readonly NumericFactVerifier _verifier = new();

    private static ToolExecutionResult SampleResult() => new()
    {
        ToolName = "search_parcels",
        Mode = "portfolio",
        SummaryFacts = new
        {
            totalMatches = 14,
            totalAreaSqM = 42008.335,
            licensedPercent = 64.3,
            crs = "EPSG:22992",
            asOf = "2026-12-10"
        },
        Kpis =
        [
            new("total", "Parcels", "القطع", "14", "42,008.34 m² (10 Feddan)", "٤٢٬٠٠٨٫٣٤ م²", "red")
        ],
        Sources =
        [
            new(Guid.NewGuid(), 1, "NAC-A-01", "R7", 10000.0, "transacted", "/api/v1/features/1")
        ]
    };

    [Fact]
    public void AcceptsGroundedNumbersAndExactFeddanConversionsAndIdentifiers()
    {
        var result = SampleResult();
        var narrative = "يضم النطاق 14 قطعة بإجمالي 42,008.34 م² أي ما يعادل 10 فدان ونسبة ترخيص 64.3%؛ وتشمل القطعة NAC-A-01 بمساحة 10,000 م² (2.3805 فدان) وفق نظام EPSG:22992 بتاريخ 2026-12-10.";
        var check = _verifier.VerifyText(narrative, result);
        Assert.True(check.Passed, $"Unexpected violations: {string.Join(", ", check.Violations)}");
        Assert.Empty(check.Violations);
    }

    [Fact]
    public void RejectsFabricatedNumbersCountsAndAreasWithZeroTolerance()
    {
        var result = SampleResult();
        var hallucinated = "تم العثور على 29 قطعة بإجمالي مساحة 99,500 م² بنسبة ترخيص 88.5%.";
        var check = _verifier.VerifyText(hallucinated, result);
        Assert.False(check.Passed);
        Assert.Contains("29", check.Violations);
        Assert.Contains("99,500", check.Violations);
        Assert.Contains("88.5", check.Violations);
    }

    [Theory]
    [InlineData("NAC-L-259")]
    [InlineData("EPSG:32636")]
    [InlineData("2026-12-13")]
    [InlineData("R8")]
    public void RejectsCodesAndDatesMissingFromEvidence(string claim) => Assert.False(_verifier.VerifyText(claim, SampleResult()).Passed);

    [Theory]
    [InlineData("راجعت الشرط [E1].", true)]
    [InlineData("راجعت الشرط [E1] [E7].", false)]
    [InlineData("راجعت الشرط.", false)]
    [InlineData("المدة 8 أيام [E1].", true)]
    [InlineData("المدة 23 يومًا [E1].", false)]
    public void ValidatesDocumentCitationIdentifiers(string answer, bool valid)
    {
        var evidence = new ToolExecutionResult { ToolName = "search_documents", SummaryFacts = new { excerpts = new[] { new { id = "E1", Text = "8 days" }, new { id = "E2", Text = "23 days" } } } };
        Assert.Equal(valid, NumericFactVerifier.UsesRecordedCitations(answer, evidence));
    }

    [Fact]
    public void RejectsHallucinatedEasternArabicNumerals()
    {
        var result = SampleResult();
        var check = _verifier.VerifyText("إجمالي القطع هو ٩٩٩ قطعة.", result);
        Assert.False(check.Passed);
        Assert.Single(check.Violations);
    }

    [Theory]
    [InlineData("−١٤ parcels")]
    [InlineData("100 parcels")]
    [InlineData("42007 m²")]
    [InlineData("14e2 parcels")]
    public void RejectsUnsupportedSignsAndNearMatches(string narrative) =>
        Assert.False(_verifier.VerifyText(narrative, SampleResult()).Passed);

    [Fact]
    public void DoesNotReleaseASplitDecimalBeforeVerification()
    {
        var buffer = new StringBuilder("There are 14.");
        Assert.Empty(NumericFactVerifier.DrainCompleteSentences(buffer, flushAll: false));
        buffer.Append("125 parcels. End");
        var sentence = Assert.Single(NumericFactVerifier.DrainCompleteSentences(buffer, flushAll: false));
        Assert.False(_verifier.VerifyText(sentence, SampleResult()).Passed);
    }

    [Fact]
    public void SentenceBufferedDrainPreservesDecimalsUntilSentenceEnds()
    {
        var sb = new StringBuilder("Area is 12.5 Feddan across 14 parcels. Next sentence incomplete");
        var completed = NumericFactVerifier.DrainCompleteSentences(sb, flushAll: false);
        Assert.Single(completed);
        Assert.Equal("Area is 12.5 Feddan across 14 parcels.", completed[0]);
        Assert.Equal(" Next sentence incomplete", sb.ToString());

        var remaining = NumericFactVerifier.DrainCompleteSentences(sb, flushAll: true);
        Assert.Single(remaining);
        Assert.Equal(" Next sentence incomplete", remaining[0]);
        Assert.Empty(sb.ToString());
    }

    [Fact]
    public void ComputesZeroCostForFastPathAndDiscountedPromptCachingCost()
    {
        Assert.Equal(0m, UsageTelemetryService.ComputeEstimatedCostUsd(1500, 120, 1200, fastPath: true));
        // 1500 prompt (1200 cached * 0.075/1M + 300 uncached * 0.15/1M) + 200 completion * 0.60/1M
        var cost = UsageTelemetryService.ComputeEstimatedCostUsd(1500, 200, 1200, fastPath: false);
        Assert.Equal(0.000255m, cost);
    }
}
