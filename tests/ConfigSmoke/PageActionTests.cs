using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Mcp;

namespace AutoGameAssistant.Tests;

public class PageActionTests
{
    [Fact]
    public void Compile_AsphaltDailyRewardPlan_Succeeds()
    {
        string path = TestPaths.Find("config", "asphalt.daily-reward.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("Asphalt", result.Plan!.Window);
        Assert.Equal("event_list", result.Plan.Loop!.Page);
        Assert.Contains(result.Plan.Pages, x => x.Key == "detail");
    }

    [Fact]
    public void Compile_UnknownExpectPage_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click", "anchor": "Start", "expect": "missing" }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("expect"));
    }

    [Fact]
    public void Compile_RepeatPressStep_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "result": { "anchors": ["继续"] } },
          "start_steps": [
            { "action": "press", "key": "Space", "double_press": true,
              "press_gap_ms": 500, "interval_ms": 600, "timeout_ms": 120000, "expect": "result" }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        PageActionStep step = result.Plan!.StartSteps[0];
        Assert.True(step.DoublePress);
        Assert.Equal(500, step.PressGapMs);
        Assert.Equal(600, step.IntervalMs);
        Assert.Equal(120000, step.TimeoutMs);
    }

    [Fact]
    public void Compile_PressGapMs_DefaultsTo80()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "press", "key": "Space", "double_press": true } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(80, result.Plan!.StartSteps[0].PressGapMs);
    }

    [Fact]
    public void Compile_PressGapMsOutOfRange_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "press", "key": "Space", "double_press": true, "press_gap_ms": 20000 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("press_gap_ms"));
    }

    [Fact]
    public void Compile_RepeatPressWithoutExpect_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "press", "key": "Space", "interval_ms": 500 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("interval_ms") && x.Contains("expect"));
    }

    [Fact]
    public void Compile_DoublePressOnClick_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click", "anchor": "Home", "double_press": true }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("double_press"));
    }

    [Fact]
    public void Compile_ClickAtStep_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click_at", "at_pct": [0.63, 0.15], "expect": "home" }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        double[]? atPct = result.Plan!.StartSteps[0].AtPct;
        Assert.NotNull(atPct);
        Assert.Equal([0.63, 0.15], atPct);
    }

    [Fact]
    public void Compile_ClickAtWithoutPct_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "click_at" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("at_pct"));
    }

    [Fact]
    public void Compile_ClickAtOutOfRange_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "click_at", "at_pct": [1.2, 0.5] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("at_pct"));
    }

    [Fact]
    public void Compile_AsphaltLeaguePlan_Succeeds()
    {
        string path = TestPaths.Find("config", "asphalt.global-league.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Null(result.Plan!.Loop);
        Assert.Contains(result.Plan.Pages, x => x.Key == "results");
        Assert.Contains(result.Plan.StartSteps, x => x.Action == "stop_if" && x.Anchor == "跳过");
    }

    [Fact]
    public void Compile_AsphaltSeasonSeriesPlan_Succeeds()
    {
        string path = TestPaths.Find("config", "asphalt.season-series.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.NotNull(result.Plan!.Loop);
        Assert.Equal("car_select", result.Plan.Loop!.Page);
        Assert.Contains(result.Plan.Loop.AdvanceSteps, x => x.Action == "click_at");
        Assert.Contains(result.Plan.Loop.Steps, x => x.Action == "press" && x.Key == "Enter" && x.DoublePress);
        Assert.Contains(result.Plan.Loop.Steps, x => x.Action == "skip_iteration_if" && x.ReturnPage == "car_select");
        GlobalClickRule reflex = Assert.Single(result.Plan.GlobalClicks);
        Assert.Equal(["错失机会", "继续"], reflex.Anchors);
        Assert.Equal(["race", "car_select", "car_detail"], reflex.ExcludePages);
        Assert.Contains(result.Plan.Loop.AdvanceSteps, x => x.Action == "back" && x.SkipIfPages.Contains("car_select"));
    }

    [Fact]
    public void Compile_SeasonRaceTemplate_Succeeds()
    {
        string path = TestPaths.Find("config", "season-race.template.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("car_select", result.Plan!.Loop!.Page);
        Assert.Empty(result.Plan.GlobalKeys);
        Assert.Single(result.Plan.GlobalClicks);
        Assert.Contains(result.Plan.Loop.Steps, x => x.Action == "wait" && x.WaitMs == 10000);
    }

    [Fact]
    public void Compile_SkipIfPages_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": {
            "home": { "anchors": ["Home"] },
            "detail": { "anchors": ["Detail"] }
          },
          "start_steps": [
            { "action": "back", "skip_if_pages": ["home", "detail"] }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(["home", "detail"], result.Plan!.StartSteps[0].SkipIfPages);
    }

    [Fact]
    public void Compile_SkipIfPagesUnknownPage_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "back", "skip_if_pages": ["missing"] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("skip_if_pages"));
    }

    [Fact]
    public void Compile_SkipIterationWithoutReturnPage_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "loop": {
            "page": "home",
            "steps": [ { "action": "skip_iteration_if", "anchor": "跳过" } ]
          }
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("return_page"));
    }

    [Fact]
    public void Compile_SkipIterationInStartSteps_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "skip_iteration_if", "anchor": "跳过", "return_page": "home" }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("skip_iteration_if"));
    }

    [Fact]
    public void Compile_AdvanceStepsWithoutNextKey_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "loop": {
            "page": "home",
            "next_key": "",
            "return_to_start": false,
            "advance_steps": [ { "action": "click_at", "at_pct": [0.9, 0.5] } ],
            "steps": []
          }
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Compile_StopIfStep_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "stop_if", "anchor": "跳过" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("stop_if", result.Plan!.StartSteps[0].Action);
    }

    [Fact]
    public void Compile_StopIfWithAnchors_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "stop_if", "anchors": ["跳过", "跳过广告"] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(["跳过", "跳过广告"], result.Plan!.StartSteps[0].Anchors);
    }

    [Fact]
    public void Compile_StopIfWithoutAnchor_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "stop_if" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("anchor"));
    }

    [Fact]
    public void StopIfHit_MatchesSingleAndMultipleAnchors()
    {
        OcrLine[] lines = [new("full", "跳过广告", 1, new OcrBox("跳过广告", 100, 100, 80, 20))];
        PageActionStep single = new() { Action = "stop_if", Anchor = "跳过" };
        PageActionStep multiple = new() { Action = "stop_if", Anchors = ["领取", "跳过"] };
        PageActionStep miss = new() { Action = "stop_if", Anchor = "继续" };

        Assert.True(PageActionExecutor.StopIfHit(lines, single));
        Assert.True(PageActionExecutor.StopIfHit(lines, multiple));
        Assert.False(PageActionExecutor.StopIfHit(lines, miss));
    }

    [Fact]
    public void Compile_GlobalClicks_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": {
            "home": { "anchors": ["Home"] },
            "result": { "anchors": ["继续"] }
          },
          "global_clicks": [
            { "anchors": ["继续", "领取"], "region_pct": [0.6, 0.65, 0.4, 0.35],
              "cooldown_ms": 3000, "exclude_pages": ["result"] }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        GlobalClickRule rule = Assert.Single(result.Plan!.GlobalClicks);
        Assert.Equal(["继续", "领取"], rule.Anchors);
        Assert.Equal([0.6, 0.65, 0.4, 0.35], rule.RegionPct!);
        Assert.Equal(3000, rule.CooldownMs);
        Assert.Equal(["result"], rule.ExcludePages);
    }

    [Fact]
    public void Compile_GlobalClicks_DefaultsToFullScreenAndTwoSeconds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_clicks": [ { "anchors": ["领取"] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        GlobalClickRule rule = Assert.Single(result.Plan!.GlobalClicks);
        Assert.Null(rule.RegionPct);
        Assert.Equal(2000, rule.CooldownMs);
        Assert.Empty(rule.ExcludePages);
    }

    [Fact]
    public void Compile_GlobalClicksWithoutAnchors_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_clicks": [ { "region_pct": [0.6, 0.65, 0.4, 0.35] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("global_clicks") && x.Contains("anchor"));
    }

    [Fact]
    public void Compile_GlobalClicksRegionOutOfRange_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_clicks": [ { "anchors": ["继续"], "region_pct": [0.7, 0.7, 0.5, 0.5] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("region_pct"));
    }

    [Fact]
    public void Compile_GlobalClicksUnknownExcludePage_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_clicks": [ { "anchors": ["继续"], "exclude_pages": ["missing"] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("exclude_pages"));
    }

    [Fact]
    public void GlobalClicks_InRegion_FiltersByCenter()
    {
        OcrLine top = new("full", "继续", 1, new OcrBox("继续", 100, 20, 60, 20));
        OcrLine bottomRight = new("full", "领取", 1, new OcrBox("领取", 700, 800, 60, 20));
        OcrLine[] lines = [top, bottomRight];

        IReadOnlyList<OcrLine> selected =
            GlobalClickTracker.InRegion(lines, 1000, 1000, [0.6, 0.6, 0.4, 0.4]);

        Assert.Equal([bottomRight], selected);
    }

    [Fact]
    public void GlobalClicks_InRegion_NoRegionKeepsAll()
    {
        OcrLine line = new("full", "继续", 1, new OcrBox("继续", 100, 20, 60, 20));

        Assert.Equal([line], GlobalClickTracker.InRegion([line], 1000, 1000, null));
    }

    [Fact]
    public void GlobalClicks_AppliesOncePerCooldown()
    {
        PageActionPlan plan = GlobalClickPlan();
        GlobalClickTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        ObserveOutcome obs = GlobalClickObservation(800, 800);

        Assert.True(tracker.Apply(plan, IntPtr.Zero, injector, obs));
        Assert.Equal(1, injector.Clicks);
        Assert.False(tracker.Apply(plan, IntPtr.Zero, injector, obs));
        Assert.Equal(1, injector.Clicks);
    }

    [Fact]
    public void GlobalClicks_ExcludedPageSkips()
    {
        PageActionPlan plan = GlobalClickPlan();
        plan.GlobalClicks[0].ExcludePages = ["home"];
        GlobalClickTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();

        Assert.False(tracker.Apply(plan, IntPtr.Zero, injector, GlobalClickObservation(800, 800)));
        Assert.Equal(0, injector.Clicks);
    }

    [Fact]
    public void GlobalClicks_RegionBlocksOutsideAnchor()
    {
        PageActionPlan plan = GlobalClickPlan();
        GlobalClickTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        OcrLine line = new("full", "领取", 1, new OcrBox("领取", 40, 40, 60, 20));
        ObserveOutcome obs = new(800, 800, [line], null, null);

        Assert.False(tracker.Apply(plan, IntPtr.Zero, injector, obs));
        Assert.Equal(0, injector.Clicks);
    }

    [Fact]
    public void Compile_GlobalKeys_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": {
            "home": { "anchors": ["Home"] },
            "race": { "anchors": ["连接失败"] }
          },
          "global_keys": [
            { "anchors": ["连接失败"], "key": "Escape", "cooldown_ms": 5000 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        GlobalKeyRule rule = Assert.Single(result.Plan!.GlobalKeys);
        Assert.Equal(["连接失败"], rule.Anchors);
        Assert.Equal("Escape", rule.Key);
        Assert.Equal(5000, rule.CooldownMs);
    }

    [Fact]
    public void Compile_GlobalKeysWithoutAnchors_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_keys": [ { "key": "Escape" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("global_keys") && x.Contains("anchor"));
    }

    [Fact]
    public void Compile_GlobalKeysWithoutKey_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_keys": [ { "anchors": ["连接失败"] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("global_keys") && x.Contains("key"));
    }

    [Fact]
    public void Compile_GlobalKeysUnknownExcludePage_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_keys": [ { "anchors": ["连接失败"], "key": "Escape", "exclude_pages": ["missing"] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("exclude_pages"));
    }

    [Fact]
    public void GlobalKeys_AppliesOncePerCooldown()
    {
        PageActionPlan plan = GlobalKeyPlan();
        GlobalKeyTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        ObserveOutcome obs = GlobalKeyObservation();

        Assert.True(tracker.Apply(plan, IntPtr.Zero, injector, obs));
        Assert.Equal(1, injector.Keys);
        Assert.Equal(0x1B, injector.LastVk);
        Assert.False(tracker.Apply(plan, IntPtr.Zero, injector, obs));
        Assert.Equal(1, injector.Keys);
    }

    [Fact]
    public void GlobalKeys_ExcludedPageSkips()
    {
        PageActionPlan plan = GlobalKeyPlan();
        plan.GlobalKeys[0].ExcludePages = ["home"];
        GlobalKeyTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();

        Assert.False(tracker.Apply(plan, IntPtr.Zero, injector, GlobalKeyObservation()));
        Assert.Equal(0, injector.Keys);
    }

    [Fact]
    public void Compile_GlobalKeysRegionOutOfRange_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_keys": [
            { "anchors": ["通行证"], "key": "Escape", "region_pct": [0.8, 0.8, 0.4, 0.4] }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("region_pct"));
    }

    [Fact]
    public void GlobalKeys_RegionBlocksBottomNavigation()
    {
        PageActionPlan plan = GlobalKeyPlan();
        plan.GlobalKeys[0].Anchors = ["通行证"];
        plan.GlobalKeys[0].RegionPct = [0.2, 0.2, 0.6, 0.6];
        GlobalKeyTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        ObserveOutcome obs = new(800, 800,
            [new OcrLine("full", "传奇通行证", 1, new OcrBox("传奇通行证", 300, 740, 100, 30))], null, null);

        Assert.False(tracker.Apply(plan, IntPtr.Zero, injector, obs));
        Assert.Equal(0, injector.Keys);
    }

    [Fact]
    public void GlobalKeys_RegionAllowsCenterPopup()
    {
        PageActionPlan plan = GlobalKeyPlan();
        plan.GlobalKeys[0].Anchors = ["通行证"];
        plan.GlobalKeys[0].RegionPct = [0.2, 0.2, 0.6, 0.6];
        GlobalKeyTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        ObserveOutcome obs = new(800, 800,
            [new OcrLine("full", "传奇通行证", 1, new OcrBox("传奇通行证", 300, 300, 100, 30))], null, null);

        Assert.True(tracker.Apply(plan, IntPtr.Zero, injector, obs));
        Assert.Equal(1, injector.Keys);
    }

    [Fact]
    public void GlobalKeys_NoMatchSkips()
    {
        GlobalKeyTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        ObserveOutcome obs = new(800, 800,
            [new OcrLine("full", "Home", 1, new OcrBox("Home", 60, 60, 60, 20))], null, null);

        Assert.False(tracker.Apply(GlobalKeyPlan(), IntPtr.Zero, injector, obs));
        Assert.Equal(0, injector.Keys);
    }

    private static PageActionPlan GlobalKeyPlan() => new()
    {
        Window = "Game",
        Pages = new Dictionary<string, PageActionPage>
        {
            ["home"] = new() { Anchors = ["Home"] },
            ["race"] = new() { Anchors = ["连接失败"] }
        },
        GlobalKeys =
        [
            new GlobalKeyRule { Anchors = ["连接失败"], Key = "Escape", CooldownMs = 60000 }
        ]
    };

    private static ObserveOutcome GlobalKeyObservation() => new(
        800,
        800,
        [
            new OcrLine("full", "Home", 1, new OcrBox("Home", 60, 60, 60, 20)),
            new OcrLine("full", "连接失败", 1, new OcrBox("连接失败", 500, 500, 80, 20))
        ],
        null,
        null);

    private static PageActionPlan GlobalClickPlan() => new()
    {
        Window = "Game",
        Pages = new Dictionary<string, PageActionPage>
        {
            ["home"] = new() { Anchors = ["Home"] }
        },
        GlobalClicks =
        [
            new GlobalClickRule
            {
                Anchors = ["领取"],
                RegionPct = [0.6, 0.6, 0.4, 0.4],
                CooldownMs = 60000
            }
        ]
    };

    private static ObserveOutcome GlobalClickObservation(int width, int height) => new(
        width,
        height,
        [
            new OcrLine("full", "Home", 1, new OcrBox("Home", 60, 60, 60, 20)),
            new OcrLine("full", "领取", 1, new OcrBox("领取", 650, 650, 60, 20))
        ],
        null,
        null);

    private sealed class TrackingInjector : IKeyInjector
    {
        public int Clicks { get; private set; }
        public int Keys { get; private set; }
        public int LastVk { get; private set; }
        public bool Available => true;

        public bool Send(int vk, int holdMs, int burst)
        {
            Keys++;
            LastVk = vk;
            return true;
        }

        public bool SendClick(int screenX, int screenY)
        {
            Clicks++;
            return true;
        }
    }

    private sealed class TrackingProbe : IFocusProbe
    {
        public bool IsAlive(IntPtr target) => true;
        public bool IsForeground(IntPtr target) => true;
        public bool IsHeld(int vk) => false;

        public bool TryClientPoint(
            IntPtr target, double pctX, double pctY, out int screenX, out int screenY)
        {
            screenX = (int)(pctX * 1000);
            screenY = (int)(pctY * 1000);
            return true;
        }
    }

    [Fact]
    public void PageActionJson_IncludesItems()
    {
        PageActionResult result = new(true, 1, [new PageActionItem(1, "card", "completed")], "no_new_items");

        string json = McpServer.PageActionJson(result);

        Assert.Contains("\"items\"", json);
        Assert.Contains("\"status\":\"completed\"", json);
    }
}
