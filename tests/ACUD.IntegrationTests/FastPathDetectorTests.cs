using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Assistant.Tools.Common;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class FastPathDetectorTests
{
    private readonly FastPathDetector _detector = new();

    private static ToolExecutionContext DefaultContext(string? activeParcel = null, string? activeDistrict = null) => new()
    {
        ActorId = Guid.NewGuid(),
        Language = "ar",
        RawQuestion = string.Empty,
        ActiveParcelLabel = activeParcel,
        ActiveDistrict = activeDistrict
    };

    [Theory]
    [InlineData("NAC-A-01", "NAC-A-01")]
    [InlineData("بيانات قطعة NAC-B-03", "NAC-B-03")]
    [InlineData("NAC-A-١٥", "NAC-A-15")]
    [InlineData("MU-٢٠", "MU-20")]
    public void DetectsDirectParcelQueriesAndNormalizesEasternArabicDigits(string input, string expectedCode)
    {
        var route = _detector.TryDetect(input, null, null, null, DefaultContext());
        Assert.NotNull(route);
        Assert.Equal("search_parcels", route!.ToolName);
        Assert.Equal(expectedCode, route.Arguments.GetProperty("query").GetString());
    }

    [Theory]
    [InlineData("هات كل قطع المحفظة")]
    [InlineData("list all parcels")]
    [InlineData("عايز جميع الأراضي في جدول")]
    public void DetectsAllParcelsTableRequestsAsZeroCostFastPath(string input)
    {
        var route = _detector.TryDetect(input, null, null, null, DefaultContext());
        Assert.NotNull(route);
        Assert.Equal("query_filtered_table", route!.ToolName);
    }

    [Theory]
    [InlineData("dashboard_metrics", "get_dashboard_metrics")]
    [InlineData("data_quality_audit", "run_data_quality_audit")]
    [InlineData("all_parcels_table", "query_filtered_table")]
    [InlineData("executive_brief", "generate_executive_brief")]
    public void RoutesUiActionOverridesDirectly(string overrideKey, string expectedTool)
    {
        var route = _detector.TryDetect("trigger", null, null, overrideKey, DefaultContext("NAC-A-01", "R7"));
        Assert.NotNull(route);
        Assert.Equal(expectedTool, route!.ToolName);
        Assert.Equal("ui_action", route.Reason);
    }

    [Fact]
    public void RemovedPortfolioActionDoesNotRoute()
    {
        Assert.Null(_detector.TryDetect("trigger", null, null, "optimize_portfolio", DefaultContext("NAC-A-01", "R7")));
    }

    [Theory]
    [InlineData("اعمل لوحة هندسية للقطعة NAC-A-01")]
    [InlineData("قارن بين NAC-A-01 و NAC-B-02")]
    [InlineData("تاريخ التعديلات لـ NAC-A-01")]
    [InlineData("هات ملفات ومستندات NAC-A-01")]
    public void DoesNotMisrouteSecondaryIntentParcelQuestionsIntoSimpleSearch(string input)
    {
        var route = _detector.TryDetect(input, null, null, null, DefaultContext());
        Assert.Null(route);
    }

    [Fact]
    public void ExplicitFeatureIdRoutesImmediatelyToSearchParcels()
    {
        var fid = Guid.Parse("3f7b04d1-d125-40e8-b7a4-c9149392b646");
        var route = _detector.TryDetect("inspect this parcel", null, fid, null, DefaultContext());
        Assert.NotNull(route);
        Assert.Equal("search_parcels", route!.ToolName);
        Assert.Equal("explicit_feature_id", route.Reason);
        Assert.Equal(fid.ToString("D"), route.Arguments.GetProperty("query").GetString());
    }
}
