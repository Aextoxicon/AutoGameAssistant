using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class PageMatcherTests
{
    private static CoordinateTable Table() => new()
    {
        Rois = [new RoiDef { Id = "title", Pct = [0.05, 0.1, 0.4, 0.1] }]
    };

    private static PageDef Page(string id, params PageAnchor[] anchors) => new() { Id = id, Anchors = [.. anchors] };

    private static PageAnchor Required(string text, string source = "") => new() { Text = text, Source = source, Required = true };

    private static PageAnchor Optional(string text) => new() { Text = text };

    private static OcrLine Line(string text, double x = 100, double y = 150) =>
        new("screen", text, 1, new OcrBox(text, x, y, 100, 30));

    [Fact]
    public void Match_UniquePage_UsesOptionalAnchorToBreakTie()
    {
        PageDef home = Page("home", Required("开始限时赛事"), Optional("探索赛事"));
        PageDef list = Page("list", Required("开始限时赛事"), Optional("精选奖励"));

        PageRecognition result = PageMatcher.Match(
            [Line("开始限时赛事"), Line("精选奖励")], [home, list], Table(), 1920, 1080);

        Assert.Equal(PageMatchStatus.Unique, result.Status);
        Assert.Equal("list", result.PageId);
        Assert.Single(result.Candidates);
    }

    [Fact]
    public void Match_SharedRequiredAnchor_ReturnsAmbiguous()
    {
        PageDef first = Page("first", Required("每日赛事"));
        PageDef second = Page("second", Required("每日赛事"));

        PageRecognition result = PageMatcher.Match([Line("每日赛事")], [first, second], Table(), 1920, 1080);

        Assert.Equal(PageMatchStatus.Ambiguous, result.Status);
        Assert.Null(result.PageId);
        Assert.Equal(2, result.Candidates.Count);
    }

    [Fact]
    public void Match_MissingRequiredAnchor_ReturnsUnknown()
    {
        PageDef page = Page("detail", Required("自动领取"), Optional("比赛"));

        PageRecognition result = PageMatcher.Match([Line("比赛")], [page], Table(), 1920, 1080);

        Assert.Equal(PageMatchStatus.Unknown, result.Status);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void Match_RoiAnchor_RejectsTextOutsideRoi()
    {
        PageDef page = Page("detail", Required("自动领取", "title"));

        PageRecognition outside = PageMatcher.Match([Line("自动领取", 1500, 800)], [page], Table(), 1920, 1080);
        PageRecognition inside = PageMatcher.Match([Line("自动领取", 200, 180)], [page], Table(), 1920, 1080);

        Assert.Equal(PageMatchStatus.Unknown, outside.Status);
        Assert.Equal(PageMatchStatus.Unique, inside.Status);
    }

    [Fact]
    public void Match_EmptyOcr_ReturnsUnknown()
    {
        PageRecognition result = PageMatcher.Match([], [Page("home", Required("开始"))], Table(), 1920, 1080);

        Assert.Equal(PageMatchStatus.Unknown, result.Status);
        Assert.Null(result.PageId);
    }

    [Fact]
    public void Validator_RejectsPageWithoutRequiredAnchor()
    {
        GameConfig config = ValidConfig();
        config.Pages = [Page("home", Optional("探索赛事"))];

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("required"));
    }

    [Fact]
    public void Validator_RejectsUnknownPageRoi()
    {
        GameConfig config = ValidConfig();
        config.Pages = [Page("home", Required("开始", "missing"))];

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("不存在的 roi"));
    }

    [Fact]
    public void Config_RoundTrip_PreservesPageSignatures()
    {
        GameConfig config = ValidConfig();
        config.Pages = [Page("home", Required("开始限时赛事"), Optional("探索赛事"))];

        string json = System.Text.Json.JsonSerializer.Serialize(
            config, AutoGameAssistant.Contracts.AgaJsonContext.Default.GameConfig);
        GameConfig? parsed = AutoGameAssistant.Contracts.AgaJson.ParseConfig(json);

        Assert.NotNull(parsed);
        Assert.Equal("home", parsed.Pages[0].Id);
        Assert.True(parsed.Pages[0].Anchors[0].Required);
        Assert.False(parsed.Pages[0].Anchors[1].Required);
    }

    private static GameConfig ValidConfig() => new()
    {
        Meta = new ConfigMeta
        {
            GameId = "urn:autogame:game:test",
            GameName = "test",
            Namespace = ["urn:autogame:generic", "urn:autogame:game:test"]
        },
        CoordinateTable = Table()
    };
}
