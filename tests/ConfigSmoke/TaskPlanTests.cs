using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Tests;

public class TaskPlanTests
{
    [Fact]
    public void Compile_AppliesDefaults()
    {
        PlanCompileResult result = TaskPlanCompiler.Compile("{\"window\":\"Asphalt\"}");

        Assert.True(result.Success);
        Assert.Equal("Right", result.Plan!.NextKey);
        Assert.Equal("Left", result.Plan.BackKey);
        Assert.Equal(["领取"], result.Plan.ClaimAnchors);
        Assert.Equal(30, result.Plan.MaxCards);
        Assert.True(result.Plan.ReturnToStart);
    }

    [Fact]
    public void Compile_RejectsMissingWindow()
    {
        PlanCompileResult result = TaskPlanCompiler.Compile("{}");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("window"));
    }

    [Fact]
    public void FindClaims_MatchesEveryVisibleOccurrence()
    {
        OcrLine[] lines = [Line("领取", 900, 800), Line("领取", 950, 800), Line("领取", 1400, 800), Line("进入", 900, 600)];

        IReadOnlyList<PlanAnchorHit> hits = TaskPlanCompiler.FindClaims(lines, ["领取"], 1920, 1080);

        Assert.Equal(2, hits.Count);
    }

    [Fact]
    public void Fingerprint_UsesPageTitle()
    {
        OcrLine[] lines = [Line("每周竞赛", 100, 200), Line("精选奖励", 1600, 200)];

        string fingerprint = TaskPlanCompiler.Fingerprint(lines, 1920, 1080);

        Assert.Equal("每周竞赛", fingerprint);
    }

    [Fact]
    public void Cli_ParsesRunPlanSubcommand()
    {
        CliOptions options = Cli.Parse(["run-plan", "build/daily-scan.plan.json"]);

        Assert.Equal("build/daily-scan.plan.json", options.RunPlanPath);
    }

    [Fact]
    public void Bootstrap_RunPlanMissingFile_ReturnsError()
    {
        Assert.Equal(66, Bootstrap.Run(["run-plan", "/no/such/plan.json"]));
    }

    private static OcrLine Line(string text, double x, double y) =>
        new("screen", text, 1, new OcrBox(text, x, y, 100, 30));
}
