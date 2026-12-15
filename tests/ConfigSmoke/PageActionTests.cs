using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Mcp;

namespace AutoGameAssistant.Tests;

public class PageActionTests
{
    [Fact]
    public void ParsePlan_ReadsSpatialBands()
    {
        const string json = """
        {
          "window": "Game",
          "spatial": {
            "roi": [10, 20, 300, 400],
            "arrow_band": {"h_min": 10, "h_max": 40, "s_min": 50, "s_max": 170, "v_min": 200, "v_max": 255},
            "target_band": {"h_min": 70, "h_max": 110, "s_min": 80, "s_max": 250, "v_min": 120, "v_max": 255}
          },
          "pages": { "home": { "anchors": ["Home"] } }
        }
        """;

        PageActionPlan plan = AgaJson.ParsePageActionPlan(json)!;

        Assert.Equal([10, 20, 300, 400], plan.Spatial!.Roi!);
        Assert.Equal(10, plan.Spatial.ArrowBand!.HMin);
        Assert.Equal(170, plan.Spatial.ArrowBand.SMax);
        Assert.Equal(70, plan.Spatial.TargetBand!.HMin);
        Assert.Equal(255, plan.Spatial.TargetBand.VMax);
    }

    [Fact]
    public void Compile_NteNavigationPlan_Succeeds()
    {
        string path = TestPaths.Find("config", "nte", "navigation.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.NotNull(result.Plan!.Spatial);
        Assert.Equal(15, result.Plan.Spatial.ArrowBand!.HMin);
    }

    [Fact]
    public void Compile_AsphaltDailyRewardPlan_Succeeds()
    {
        string path = TestPaths.Find("config", "asphalt", "daily-reward.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("Asphalt - v", result.Plan!.Window);
        Assert.Equal("event_list", result.Plan.Loop!.Page);
        Assert.Contains(result.Plan.Pages, x => x.Key == "detail");
    }

    [Fact]
    public void Compile_AsphaltGlobalLeaguePlan_Succeeds()
    {
        string path = TestPaths.Find("config", "asphalt", "global-league.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains(result.Plan!.LabelMap.Keys, k => k == "黄金");
        Assert.Contains(result.Plan.Loop!.Steps, s =>
            s.Action == "click_at" && s.AtPct is { Length: 2 } pct
            && pct[0] == 0.67 && pct[1] == 0.155);
    }

    [Fact]
    public void Compile_Lint_RejectsAdjacentDuplicateSteps()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "loop": { "page": "home", "next_key": "Right",
            "steps": [
              { "action": "click_at", "at_pct": [0.5, 0.5], "wait_ms": 800 },
              { "action": "click_at", "at_pct": [0.5, 0.5], "wait_ms": 1200 }
            ] }
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("loop.steps[1] 与上一步完全相同"));
    }

    [Fact]
    public void Compile_Lint_AllowsDuplicateSeparatedByWait()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click_at", "at_pct": [0.5, 0.5] },
            { "action": "wait", "wait_ms": 1000 },
            { "action": "click_at", "at_pct": [0.5, 0.5] }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Compile_Lint_WarnsClickAtTimeoutWithoutExpect()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click_at", "at_pct": [0.5, 0.5], "timeout_ms": 8000 }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains(result.Warnings, w => w.Contains("start_steps[0] click_at"));
    }

    [Fact]
    public void ValidatePlan_ReturnsAllErrorsAndStats()
    {
        const string bad = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click", "anchor": "Start", "expect": "missing" }
          ],
          "loop": { "page": "home", "next_key": "Right",
            "steps": [
              { "action": "click_at", "at_pct": [0.5, 0.5] },
              { "action": "click_at", "at_pct": [0.5, 0.5] }
            ] }
        }
        """;
        using JsonDocument doc = JsonDocument.Parse("{\"plan_json\":" + JsonSerializer.Serialize(bad) + "}");

        (string text, bool isError) = McpServer.ValidatePlan(doc.RootElement);

        Assert.True(isError);
        Assert.Contains("\"errors\":[", text);
        Assert.Contains("expect", text);
        Assert.Contains("完全相同", text);
        Assert.DoesNotContain("\"stats\"", text);
    }

    [Fact]
    public void ValidatePlan_ReturnsStatsForValidPlan()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "loop": { "page": "home", "next_key": "Right", "max_iterations": 5, "steps": [] }
        }
        """;
        using JsonDocument doc = JsonDocument.Parse("{\"plan_json\":" + JsonSerializer.Serialize(plan) + "}");

        (string text, bool isError) = McpServer.ValidatePlan(doc.RootElement);

        Assert.False(isError);
        Assert.Contains("\"ok\":true", text);
        Assert.Contains("\"max_iterations\":5", text);
    }

    [Fact]
    public void Compile_RejectsInvalidConfigs()
    {
        (string Json, Func<string, bool>[] Checks)[] cases =
        [
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "click", "anchor": "Start", "expect": "missing" }
              ]
            }
            """, [x => x.Contains("expect")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "press", "key": "Space", "double_press": true, "press_gap_ms": 20000 }
              ]
            }
            """, [x => x.Contains("press_gap_ms")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "press", "key": "Space", "interval_ms": 500 }
              ]
            }
            """, [x => x.Contains("interval_ms") && x.Contains("expect")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "press", "key": "W", "hold_ms": 20000 }
              ]
            }
            """, [x => x.Contains("hold_ms")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "click", "anchor": "Home", "hold_ms": 300 }
              ]
            }
            """, [x => x.Contains("hold_ms")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "mouse_move", "dx": 0, "dy": 0 }
              ]
            }
            """, [x => x.Contains("mouse_move")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "click_at", "at_pct": [0.5, 0.5], "dx": 10 }
              ]
            }
            """, [x => x.Contains("dx/dy")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "walk_to", "nav_gain": 5 } ]
            }
            """, [x => x.Contains("nav_gain")]),
            ("""
            {
              "window": "Game",
              "close_pct": [1.2, 0.05],
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": []
            }
            """, [x => x.Contains("close_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "wait", "double_press": true }
              ]
            }
            """, [x => x.Contains("double_press")]),
            ("""
            {
              "window": "Game",
              "pages": { "phone": { "anchors": ["任务"] } },
              "start_steps": [ { "action": "drag" } ]
            }
            """, [x => x.Contains("from_pct"), x => x.Contains("to_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "phone": { "anchors": ["任务"] } },
              "start_steps": [
                { "action": "drag", "from_pct": [0.93, 0.56], "to_pct": [1.2, 0.5] }
              ]
            }
            """, [x => x.Contains("to_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "click_at", "at_pct": [0.5, 0.5], "interval_ms": 800 } ]
            }
            """, [x => x.Contains("interval_ms") && x.Contains("expect")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "click", "anchor": "Home", "until_gone": true } ]
            }
            """, [x => x.Contains("until_gone")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "wait", "until_gone": true } ]
            }
            """, [x => x.Contains("until_gone") && x.Contains("anchor")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "click_at" } ]
            }
            """, [x => x.Contains("at_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "click_at", "at_pct": [1.2, 0.5] } ]
            }
            """, [x => x.Contains("at_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "wait", "expect_any": ["missing"] } ]
            }
            """, [x => x.Contains("expect_any")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "back", "skip_if_pages": ["missing"] } ]
            }
            """, [x => x.Contains("skip_if_pages")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "loop": {
                "page": "home",
                "steps": [ { "action": "skip_iteration_if", "anchor": "跳过" } ]
              }
            }
            """, [x => x.Contains("return_page")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "skip_iteration_if", "anchor": "跳过", "return_page": "home" }
              ]
            }
            """, [x => x.Contains("skip_iteration_if")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "stop_if" } ]
            }
            """, [x => x.Contains("anchor")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "click_if", "at_pct": [0.63, 0.15] } ]
            }
            """, [x => x.Contains("click_if") && x.Contains("anchor")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [ { "action": "click_if", "anchors": ["跳过"] } ]
            }
            """, [x => x.Contains("click_if") && x.Contains("at_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_pixels": [ {
                "region_pct": [0.9, 0.0, 0.2, 0.2],
                "hsv_min": [0.0, 0.7, 0.4],
                "hsv_max": [0.06, 1.0, 1.0],
                "at_pct": [0.95, 0.1]
              } ]
            }
            """, [x => x.Contains("global_pixels") && x.Contains("region_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_clicks": [ { "region_pct": [0.6, 0.65, 0.4, 0.35] } ]
            }
            """, [x => x.Contains("global_clicks") && x.Contains("anchor")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_clicks": [ { "anchors": ["继续"], "region_pct": [0.7, 0.7, 0.5, 0.5] } ]
            }
            """, [x => x.Contains("region_pct")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_clicks": [ { "anchors": ["继续"], "exclude_pages": ["missing"] } ]
            }
            """, [x => x.Contains("exclude_pages")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_keys": [ { "key": "Escape" } ]
            }
            """, [x => x.Contains("global_keys") && x.Contains("anchor")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_keys": [ { "anchors": ["连接失败"] } ]
            }
            """, [x => x.Contains("global_keys") && x.Contains("key")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_keys": [ { "anchors": ["连接失败"], "key": "Escape", "exclude_pages": ["missing"] } ]
            }
            """, [x => x.Contains("exclude_pages")]),
            ("""
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "global_keys": [
                { "anchors": ["通行证"], "key": "Escape", "region_pct": [0.8, 0.8, 0.4, 0.4] }
              ]
            }
            """, [x => x.Contains("region_pct")]),
        ];
        foreach ((string json, Func<string, bool>[] checks) in cases)
        {
            PageActionCompileResult result = PageActionCompiler.Compile(json);
            Assert.False(result.Success, json);
            foreach (Func<string, bool> check in checks)
            {
                Assert.True(result.Errors.Any(check), json);
            }
        }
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
    public void Compile_ClickClassDoublePress_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click_any", "anchors": ["领取"], "double_press": true, "press_gap_ms": 120 },
            { "action": "click_at", "at_pct": [0.5, 0.5], "times": 2 },
            { "action": "close", "double_press": true },
            { "action": "click_label", "double_press": true }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.True(result.Plan!.StartSteps[0].DoublePress);
        Assert.Equal(120, result.Plan.StartSteps[0].PressGapMs);
        Assert.Equal(2, result.Plan.StartSteps[1].Times);
    }

    [Fact]
    public void Compile_NavigateTo_RecognitionTimeout()
    {
        string Plan(int timeout) => $$"""
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "navigate_to",
              "distance_roi": [0.04, 0.31, 0.06, 0.03],
              "readout": { "pattern": "\\d+(?=m)" },
              "far_threshold_m": 50,
              "guide_band": { "h_min": 10, "h_max": 30, "s_min": 90, "s_max": 255, "v_min": 120, "v_max": 255 },
              "guide_roi": [0, 0, 298, 298],
              "recognition_timeout_ms": {{timeout}} }
          ]
        }
        """;

        PageActionCompileResult ok = PageActionCompiler.Compile(Plan(3000));
        Assert.True(ok.Success, string.Join("; ", ok.Errors));
        Assert.Equal(3000, ok.Plan!.StartSteps[0].RecognitionTimeoutMs);

        PageActionCompileResult bad = PageActionCompiler.Compile(Plan(20000));
        Assert.False(bad.Success);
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
    public void Compile_HoldMs_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "press", "key": "W", "hold_ms": 1200, "wait_ms": 500 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(1200, result.Plan!.StartSteps[0].HoldMs);
    }

    [Fact]
    public void Compile_MouseMove_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "mouse_move", "dx": 120, "dy": -40, "wait_ms": 200 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(120, result.Plan!.StartSteps[0].Dx);
        Assert.Equal(-40, result.Plan.StartSteps[0].Dy);
    }

    [Fact]
    public void Compile_CloseAction_UsesSharedClosePct()
    {
        const string json = """
        {
          "window": "Game",
          "close_pct": [0.93, 0.06],
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "close" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal([0.93, 0.06], result.Plan!.ClosePct);
        Assert.Equal("close", result.Plan.StartSteps[0].Action);
    }

    [Fact]
    public void Compile_WalkTo_UsesSpatialDefaults()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "walk_to", "nav_ticks": 60 } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        PageActionStep step = result.Plan!.StartSteps[0];
        Assert.Equal("walk_to", step.Action);
        Assert.Equal(60, step.NavTicks);
        Assert.Equal(0.10, step.NavGain);
        Assert.Equal(15, step.NavTol);
        Assert.Equal(500, step.NavTurnSettleMs);
        Assert.Equal(200, step.NavGapMs);
    }

    [Fact]
    public void Compile_CloseActionDefaultPct()    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "close" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal([0.96, 0.058], result.Plan!.ClosePct);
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
    public void Compile_DragStep_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "phone": { "anchors": ["任务"] } },
          "start_steps": [
            { "action": "drag", "from_pct": [0.93, 0.56], "to_pct": [0.74, 0.56],
              "drag_ms": 500, "expect": "phone" }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        PageActionStep step = result.Plan!.StartSteps[0];
        double[]? fromPct = step.FromPct;
        double[]? toPct = step.ToPct;
        Assert.NotNull(fromPct);
        Assert.NotNull(toPct);
        Assert.Equal([0.93, 0.56], fromPct);
        Assert.Equal([0.74, 0.56], toPct);
        Assert.Equal(500, step.DragMs);
    }

    [Fact]
    public void Compile_ClickAtWithInterval_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "battle_done": { "anchors": ["任务完成"] } },
          "start_steps": [
            { "action": "click_at", "at_pct": [0.5, 0.5], "interval_ms": 800,
              "timeout_ms": 300000, "expect": "battle_done" }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        PageActionStep step = result.Plan!.StartSteps[0];
        Assert.NotNull(step.AtPct);
        Assert.Equal([0.5, 0.5], step.AtPct);
        Assert.Equal(800, step.IntervalMs);
        Assert.Equal(300000, step.TimeoutMs);
    }

    [Fact]
    public void Compile_WaitUntilAnchor_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "wait", "anchor": "任务完成", "timeout_ms": 300000 },
            { "action": "wait", "anchor": "资源加载中", "until_gone": true, "timeout_ms": 120000 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.False(result.Plan!.StartSteps[0].UntilGone);
        Assert.True(result.Plan.StartSteps[1].UntilGone);
        Assert.Equal("资源加载中", result.Plan.StartSteps[1].Anchor);
    }

    [Fact]
    public void ShouldAcceptClickAtPage_HitsWithoutPress()
    {
        PageActionPlan plan = new()
        {
            Window = "Game",
            Pages = new Dictionary<string, PageActionPage>
            {
                ["battle_done"] = new() { Anchors = ["任务完成"] },
                ["home"] = new() { Anchors = ["Home"] }
            }
        };
        OcrLine[] lines = [new("full", "任务完成", 1, new OcrBox("任务完成", 10, 10, 60, 20))];

        Assert.True(PageActionExecutor.ShouldAcceptClickAtPage(plan, lines, "battle_done", []));
        Assert.True(PageActionExecutor.ShouldAcceptClickAtPage(plan, lines, null, ["battle_done", "home"]));
        Assert.False(PageActionExecutor.ShouldAcceptClickAtPage(plan, lines, "home", []));
        Assert.False(PageActionExecutor.ShouldAcceptClickAtPage(plan, null, "battle_done", []));
    }

    [Fact]
    public void RunSteps_FailedStatus_DoesNotContinue()
    {
        PageActionPlan plan = new()
        {
            Window = "Game",
            Pages = new Dictionary<string, PageActionPage> { ["home"] = new() { Anchors = ["Home"] } },
            StartSteps = [new PageActionStep { Action = "press", Key = "Enter" }]
        };
        var executor = new PageActionExecutor();

        bool ok = executor.RunSteps(plan, plan.StartSteps, "start_steps", IntPtr.Zero,
            new TrackingInjector(), out PageStepStatus status, out string error);

        Assert.False(ok);
        Assert.Equal(PageStepStatus.Failed, status);
        Assert.Contains("start_steps[0] press", error);
    }

    [Fact]
    public void RunSteps_StartAt_SkipsEarlierSteps()
    {
        PageActionPlan plan = new()
        {
            Window = "Game",
            Pages = new Dictionary<string, PageActionPage> { ["home"] = new() { Anchors = ["Home"] } },
            StartSteps =
            [
                new PageActionStep { Action = "press", Key = "Enter" },
                new PageActionStep { Action = "wait", WaitMs = 1 }
            ]
        };
        var executor = new PageActionExecutor();

        bool ok = executor.RunSteps(plan, plan.StartSteps, "start_steps", IntPtr.Zero,
            new TrackingInjector(), out PageStepStatus status, out string error, 1);

        Assert.True(ok, error);
        Assert.Equal(PageStepStatus.Continue, status);
    }

    [Fact]
    public void Cli_ParseGoOn_AcceptsBareAndNamedForms()
    {
        Assert.Equal("3", Cli.Parse(["run-plan", "a.json", "--go-on", "3"]).GoOn);
        Assert.Equal("loop.steps:2", Cli.Parse(["run-plan", "a.json", "--go-on", "loop.steps:2"]).GoOn);
        Assert.Null(Cli.Parse(["run-plan", "a.json"]).GoOn);
    }

    [Fact]
    public void TryParseGoOn_SplitsBareAndNamedIndexes()
    {
        Assert.True(Bootstrap.TryParseGoOn("3", out string p1, out int i1));
        Assert.Equal(PageActionExecutor.GoOnStart, p1);
        Assert.Equal(3, i1);

        Assert.True(Bootstrap.TryParseGoOn("loop.steps:2", out string p2, out int i2));
        Assert.Equal(PageActionExecutor.GoOnLoop, p2);
        Assert.Equal(2, i2);

        Assert.False(Bootstrap.TryParseGoOn("bad:x", out _, out _));
        Assert.False(Bootstrap.TryParseGoOn("-1", out _, out _));
        Assert.False(Bootstrap.TryParseGoOn("loop.steps", out _, out _));
    }

    [Fact]
    public void RunPlan_GoOnOutOfRange_Returns64()
    {
        string path = TestPaths.Find("config", "asphalt", "daily-reward.plan.json");

        Assert.Equal(64, Bootstrap.Run(["run-plan", path, "--go-on", "9999"]));
        Assert.Equal(64, Bootstrap.Run(["run-plan", path, "--go-on", "start_steps:x"]));
    }

    [Fact]
    public void FailureDump_WritesLogWithoutFrame()
    {
        string root = "build/test-faildump-" + Guid.NewGuid().ToString("N");
        string old = PlanFailureDump.Root;
        PlanFailureDump.Root = root;
        try
        {
            PlanFailureDump.Save("不存在的窗口", "step_failed: start_steps[0] press: 失败 @no_page");

            string[] dirs = Directory.GetDirectories(root);
            Assert.Single(dirs);
            string log = File.ReadAllText(Path.Combine(dirs[0], "failure.log"));
            Assert.Contains("step_failed", log);
            Assert.Contains("<no frame>", log);
            Assert.False(File.Exists(Path.Combine(dirs[0], "frame.bmp")));
        }
        finally
        {
            PlanFailureDump.Root = old;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FailureDump_PrunesDumpsOlderThanOneWeek()
    {
        string root = "build/test-faildump-" + Guid.NewGuid().ToString("N");
        string old = PlanFailureDump.Root;
        PlanFailureDump.Root = root;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "20260101-000000-plan"));
            File.WriteAllText(Path.Combine(root, "20260101-000000-plan", "failure.log"), "old");
            Directory.CreateDirectory(Path.Combine(root, "random-notes"));
            PlanFailureDump.Save("不存在的窗口", "step_failed: x");

            Assert.Empty(Directory.GetDirectories(root, "20260101-000000-plan"));
            Assert.Single(Directory.GetDirectories(root, "random-notes"));
            Assert.Single(Directory.GetDirectories(root, "*-plan"));
        }
        finally
        {
            PlanFailureDump.Root = old;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void WaitForFingerprintChange_RejectsUnchangedVehicle()
    {
        PageActionPlan plan = FingerprintPlan();
        ObserveOutcome same = FingerprintObservation("FERRARI");

        bool changed = PageActionExecutor.WaitForFingerprintChange(plan, "detail",
            PageActionExecutor.Fingerprint(plan, "detail", same.Lines, same.W, same.H),
            () => same, null, out string error, 20);

        Assert.False(changed);
        Assert.Contains("指纹未变化", error);
    }

    [Fact]
    public void WaitForFingerprintChange_AcceptsNewVehicle()
    {
        PageActionPlan plan = FingerprintPlan();
        ObserveOutcome first = FingerprintObservation("FERRARI");
        Queue<ObserveOutcome> observations = new([first, FingerprintObservation("PAGANI")]);

        bool changed = PageActionExecutor.WaitForFingerprintChange(plan, "detail",
            PageActionExecutor.Fingerprint(plan, "detail", first.Lines, first.W, first.H),
            () => observations.Dequeue(), null, out _, 1000);

        Assert.True(changed);
    }

    [Fact]
    public void Fingerprint_SameTextDifferentPosition_Differs()
    {
        PageActionPlan plan = FingerprintPlan();
        ObserveOutcome first = new(100, 100,
            [new OcrLine("full", "领取", 1, new OcrBox("领取", 10, 10, 60, 20))], null, null);
        ObserveOutcome second = new(100, 100,
            [new OcrLine("full", "领取", 1, new OcrBox("领取", 10, 50, 60, 20))], null, null);

        string a = PageActionExecutor.Fingerprint(plan, "detail", first.Lines, first.W, first.H);
        string b = PageActionExecutor.Fingerprint(plan, "detail", second.Lines, second.W, second.H);

        Assert.NotEqual(a, b);
        Assert.Contains("领取", a);
    }

    [Fact]
    public void Fingerprint_SmallJitter_Same()
    {
        PageActionPlan plan = FingerprintPlan();
        ObserveOutcome first = new(400, 400,
            [
                new OcrLine("full", "性能分", 1, new OcrBox("性能分", 40, 40, 240, 80)),
                new OcrLine("full", "FERRARI", 1, new OcrBox("FERRARI", 40, 160, 240, 80))
            ], null, null);
        ObserveOutcome second = new(400, 400,
            [
                new OcrLine("full", "性能分", 1, new OcrBox("性能分", 42, 42, 240, 80)),
                new OcrLine("full", "FERRARI", 1, new OcrBox("FERRARI", 42, 162, 240, 80))
            ], null, null);

        Assert.Equal(
            PageActionExecutor.Fingerprint(plan, "detail", first.Lines, first.W, first.H),
            PageActionExecutor.Fingerprint(plan, "detail", second.Lines, second.W, second.H));
    }

    private static PageActionPlan FingerprintPlan() => new()
    {
        Window = "Game",
        Pages = new Dictionary<string, PageActionPage>
        {
            ["detail"] = new() { Anchors = ["性能分"], IdentityPct = [0, 0, 1, 1] }
        }
    };

    private static ObserveOutcome FingerprintObservation(string car) => new(100, 100,
        [
            new OcrLine("full", "性能分", 1, new OcrBox("性能分", 10, 10, 60, 20)),
            new OcrLine("full", car, 1, new OcrBox(car, 10, 40, 60, 20))
        ], null, null);

    [Fact]
    public void Compile_ExpectAny_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": {
            "results": { "anchors": ["Results"] },
            "home": { "anchors": ["Home"] }
          },
          "start_steps": [ { "action": "wait", "expect_any": ["results", "home"], "timeout_expect_any": ["home"] } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(["results", "home"], result.Plan!.StartSteps[0].ExpectAny);
        Assert.Equal(["home"], result.Plan.StartSteps[0].TimeoutExpectAny);
    }

    [Fact]
    public void MatchesExpect_AcceptsAnyListedPage()
    {
        PageActionPlan plan = new()
        {
            Window = "Game",
            Pages = new Dictionary<string, PageActionPage>
            {
                ["results"] = new() { Anchors = ["Results"] },
                ["home"] = new() { Anchors = ["Home"] }
            }
        };
        OcrLine[] lines = [new("full", "Home", 1, new OcrBox("Home", 10, 10, 60, 20))];

        Assert.True(PageActionExecutor.MatchesExpect(plan, lines, null, ["results", "home"]));
        Assert.False(PageActionExecutor.MatchesExpect(plan, lines, "results", []));
        Assert.False(PageActionExecutor.ShouldAcceptPressPage(false, plan, lines, null, ["home"]));
        Assert.True(PageActionExecutor.ShouldAcceptPressPage(true, plan, lines, null, ["home"]));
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
    public void StopIfHit_MatchesSingleAndMultipleAnchors()
    {
        OcrLine[] lines = [new("full", "跳过广告", 1, new OcrBox("跳过广告", 100, 100, 80, 20))];
        PageActionStep single = new() { Action = "stop_if", Anchor = "跳过" };
        PageActionStep multiple = new() { Action = "stop_if", Anchors = ["领取", "跳过"] };
        PageActionStep miss = new() { Action = "stop_if", Anchor = "继续" };

        Assert.True(PageActionExecutor.StopIfHit(lines, 100, 100, single));
        Assert.True(PageActionExecutor.StopIfHit(lines, 100, 100, multiple));
        Assert.False(PageActionExecutor.StopIfHit(lines, 100, 100, miss));
    }

    [Fact]
    public void Compile_ClickIfStep_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click_if", "anchors": ["免费", "免费试驾"], "unless": true, "at_pct": [0.63, 0.15] }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        PageActionStep step = result.Plan!.StartSteps[0];
        Assert.Equal(["免费", "免费试驾"], step.Anchors);
        Assert.True(step.Unless);
        Assert.NotNull(step.AtPct);
        Assert.Equal([0.63, 0.15], step.AtPct!);
    }

    [Fact]
    public void ClickIfHit_HonorsUnless()
    {
        OcrLine[] lines = [new("full", "免费试驾", 1, new OcrBox("免费试驾", 100, 100, 80, 20))];
        PageActionStep hit = new() { Action = "click_if", Anchors = ["免费"], AtPct = [0.5, 0.5] };
        PageActionStep hitInverted = new() { Action = "click_if", Anchors = ["免费"], AtPct = [0.5, 0.5], Unless = true };
        PageActionStep missInverted = new() { Action = "click_if", Anchors = ["跳过"], AtPct = [0.5, 0.5], Unless = true };

        Assert.True(PageActionExecutor.ClickIfHit(lines, 100, 100, hit));
        Assert.False(PageActionExecutor.ClickIfHit(lines, 100, 100, hitInverted));
        Assert.True(PageActionExecutor.ClickIfHit(lines, 100, 100, missInverted));
    }

    [Fact]
    public void Compile_LabelActions_Succeed()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "league": { "anchors": ["做好准备"] }, "grid": { "anchors": ["图纸"] } },
          "label_map": { "青铜": [0.5, 0.146], "铂金": [0.6725, 0.146] },
          "start_steps": [
            { "action": "capture_label", "interval_ms": 600, "timeout_ms": 6000, "optional": true },
            { "action": "click_label", "at_pct": [0.6253, 0.153], "wait_ms": 500 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal([0.5, 0.146], result.Plan!.LabelMap["青铜"]);
        Assert.Equal(["capture_label", "click_label"], result.Plan.StartSteps.Select(s => s.Action));
        Assert.Equal(600, result.Plan.StartSteps[0].IntervalMs);
        Assert.Equal(6000, result.Plan.StartSteps[0].TimeoutMs);
        Assert.Equal([0.6253, 0.153], result.Plan.StartSteps[1].AtPct!);
    }

    [Fact]
    public void Compile_LabelMap_RejectsOutOfRangePct()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "league": { "anchors": ["做好准备"] } },
          "label_map": { "青铜": [1.5, 0.146] },
          "start_steps": [ { "action": "capture_label" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("label_map/青铜"));
    }

    [Fact]
    public void MatchLabel_PrefersLongestName()
    {
        OcrLine[] lines = [new("full", "铂金", 1, new OcrBox("铂金", 100, 100, 40, 20))];
        PageActionPlan plan = new() { LabelMap = { ["金"] = [0.5, 0.5], ["铂金"] = [0.67, 0.15] } };

        Assert.Equal("铂金", PageActionExecutor.MatchLabel(plan, lines));
    }

    [Fact]
    public void MatchLabel_ReturnsNullWhenNoLabelVisible()
    {
        OcrLine[] lines = [new("full", "做好准备", 1, new OcrBox("做好准备", 100, 100, 80, 20))];
        PageActionPlan plan = new() { LabelMap = { ["铂金"] = [0.67, 0.15] } };

        Assert.Null(PageActionExecutor.MatchLabel(plan, lines));
    }

    [Fact]
    public void Compile_PlanCommentsAreIgnored()
    {
        const string json = """
        {
          // 标签会随分数变化，改这里即可
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          /*备忘录也可以这样写*/
          "start_steps": [ { "action": "press", "key": "Q" } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("Q", result.Plan!.StartSteps[0].Key);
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
    public void Compile_GlobalPixels_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_pixels": [ {
            "region_pct": [0.9, 0.0, 0.1, 0.2],
            "hsv_min": [0.0, 0.7, 0.4],
            "hsv_max": [0.06, 1.0, 1.0],
            "min_ratio": 0.1,
            "cooldown_ms": 2000,
            "at_pct": [0.95, 0.1]
          } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        GlobalPixelRule rule = Assert.Single(result.Plan!.GlobalPixels);
        Assert.Equal([0.95, 0.1], rule.AtPct);
        Assert.Equal(0.1, rule.MinRatio);
    }

    [Fact]
    public void Compile_GlobalPixels_Servo_DoesNotRequireAtPct()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_pixels": [ {
            "region_pct": [0.7, 0.1, 0.3, 0.4],
            "hsv_min": [0.0, 0.7, 0.4],
            "hsv_max": [0.06, 1.0, 1.0],
            "servo": true,
            "gain": 1,
            "deadzone_pct": 0.05,
            "max_dx": 100
          } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        GlobalPixelRule rule = Assert.Single(result.Plan!.GlobalPixels);
        Assert.True(rule.Servo);
        Assert.Empty(rule.AtPct);
        Assert.Equal(100, rule.MaxDx);
    }

    [Fact]
    public void Compile_MaxConsecutiveFailures_AcceptsThreshold()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "max_consecutive_failures": 3
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(3, result.Plan!.MaxConsecutiveFailures);
    }

    [Fact]
    public void FailureHelpers_ClassifyAndCircuitBreak()
    {
        Assert.Equal("@page:home", PageActionExecutor.FailureTag("home"));
        Assert.Equal("@no_page", PageActionExecutor.FailureTag(null));
        Assert.True(PageActionExecutor.ShouldCircuitBreak(1, 0));
        Assert.False(PageActionExecutor.ShouldCircuitBreak(1, 3));
        Assert.True(PageActionExecutor.ShouldCircuitBreak(3, 3));
    }

    [Fact]
    public void Compile_StopIfReadout_DoesNotRequireAnchor()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "stop_if", "readout": { "pattern": "[0-9]+" }, "value_min": 70, "value_max": 80 }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        PageActionStep step = Assert.Single(result.Plan!.StartSteps);
        Assert.NotNull(step.Readout);
        Assert.Equal(70, step.ValueMin);
        Assert.Equal(80, step.ValueMax);
    }

    [Fact]
    public void StopIfHit_ReadoutRange_MatchesNumericValue()
    {
        ReadoutDef def = new() { Pattern = "[0-9]+" };
        PageActionStep step = new() { Readout = def, ValueMin = 70, ValueMax = 80 };
        OcrLine[] lines = [new("", "耐久 77", 1, new OcrBox("耐久 77", 0, 0, 60, 20))];

        Assert.True(PageActionExecutor.StopIfHit(lines, 100, 100, step));
        Assert.False(PageActionExecutor.StopIfHit(lines, 100, 100, new PageActionStep
        {
            Readout = def, ValueMin = 80, ValueMax = 90
        }));
    }

    [Fact]
    public void StopIfHit_ReadoutRoi_ExcludesLinesOutside()
    {
        ReadoutDef def = new() { Pattern = "[0-9]+" };
        OcrLine[] lines =
        [
            new("", "伤害 28", 1, new OcrBox("伤害 28", 0, 0, 60, 20)),
            new("", "耐久 10", 1, new OcrBox("耐久 10", 0, 80, 60, 20))
        ];

        // 无ROI全屏扫，取到28超上限不触发
        Assert.False(PageActionExecutor.StopIfHit(lines, 100, 100, new PageActionStep
        {
            Readout = def, ValueMax = 20
        }));
        // 限定下侧ROI只看到10，触发
        Assert.True(PageActionExecutor.StopIfHit(lines, 100, 100, new PageActionStep
        {
            Readout = def, ValueMax = 20, ReadoutRoi = [0, 0.5, 1, 0.5]
        }));
        // ROI内没有数字，不触发
        Assert.False(PageActionExecutor.StopIfHit(lines, 100, 100, new PageActionStep
        {
            Readout = def, ValueMax = 20, ReadoutRoi = [0, 0, 0.2, 0.2]
        }));
    }

    [Fact]
    public void GlobalPixels_Servo_MovesTowardCentroid()
    {
        PageActionPlan plan = new()
        {
            Window = "Game",
            Pages = new Dictionary<string, PageActionPage> { ["home"] = new() { Anchors = ["Home"] } },
            GlobalPixels =
            [
                new GlobalPixelRule
                {
                    RegionPct = [0, 0, 1, 1],
                    HsvMin = [0, 0.7, 0.5],
                    HsvMax = [0.06, 1, 1],
                    MinRatio = 0.001,
                    CooldownMs = 60000,
                    Servo = true,
                    Gain = 1,
                    DeadzonePct = 0.05,
                    MaxDx = 100
                }
            ]
        };
        GlobalPixelTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        ObserveOutcome obs = GlobalClickObservation(100, 100);
        byte[] pixels = new byte[100 * 100 * 4];
        for (int y = 20; y < 40; y++)
        {
            for (int x = 75; x < 100; x++)
            {
                int at = (y * 100 + x) * 4;
                pixels[at + 2] = 255;
                pixels[at + 3] = 255;
            }
        }
        RoiFrame frame = new("full", 0, pixels, 100, 100, 400);

        Assert.True(tracker.Apply(plan, IntPtr.Zero, injector, obs, frame));
        Assert.Equal(0, injector.Clicks);
        (int dx, int dy) = Assert.Single(injector.Moves);
        Assert.Equal(74, dx);
        Assert.Equal(-41, dy);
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
    public void Compile_GlobalClickDelay_Succeeds()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "global_clicks": [ { "anchors": ["关闭"], "delay_ms": 3000 } ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(3000, Assert.Single(result.Plan!.GlobalClicks).DelayMs);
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
    public void GlobalPixels_AppliesOncePerCooldown()
    {
        PageActionPlan plan = new()
        {
            Window = "Game",
            Pages = new Dictionary<string, PageActionPage> { ["home"] = new() { Anchors = ["Home"] } },
            GlobalPixels =
            [
                new GlobalPixelRule
                {
                    RegionPct = [0, 0, 1, 1],
                    HsvMin = [0, 0.7, 0.5],
                    HsvMax = [0.06, 1, 1],
                    MinRatio = 0.5,
                    CooldownMs = 60000,
                    AtPct = [0.5, 0.5]
                }
            ]
        };
        GlobalPixelTracker tracker = new(1, new TrackingProbe());
        TrackingInjector injector = new();
        ObserveOutcome obs = GlobalClickObservation(100, 100);
        byte[] pixels = new byte[100 * 100 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0;
            pixels[i + 1] = 0;
            pixels[i + 2] = 255;
            pixels[i + 3] = 255;
        }
        RoiFrame frame = new("full", 0, pixels, 100, 100, 400);

        Assert.True(tracker.Apply(plan, IntPtr.Zero, injector, obs, frame));
        Assert.Equal(1, injector.Clicks);
        Assert.False(tracker.Apply(plan, IntPtr.Zero, injector, obs, frame));
        Assert.Equal(1, injector.Clicks);
    }

    [Fact]
    public void GlobalClicks_DelayReobservesBeforeClick()
    {
        PageActionPlan plan = GlobalClickPlan();
        plan.GlobalClicks[0].DelayMs = 1;
        ObserveOutcome obs = GlobalClickObservation(800, 800);
        GlobalClickTracker tracker = new(1, new TrackingProbe(), () => obs);
        TrackingInjector injector = new();

        Assert.True(tracker.Apply(plan, IntPtr.Zero, injector, obs));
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
        public List<(int Dx, int Dy)> Moves { get; } = [];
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

        public bool SendMouseMove(int dx, int dy)
        {
            Moves.Add((dx, dy));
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

    [Fact]
    public void StaleFrame_StaticScene_NeverRebuilds()
    {
        int stale = 0;
        for (int i = 0; i < 10; i++)
        {
            (stale, bool rebuild) = PageActionExecutor.StaleFrameStep(stale, 3, acted: false, digestChanged: false);
            Assert.False(rebuild);
            Assert.Equal(0, stale);
        }
    }

    [Fact]
    public void StaleFrame_DynamicScene_DigestChangesNoRebuild()
    {
        int stale = 0;
        for (int i = 0; i < 10; i++)
        {
            (stale, bool rebuild) = PageActionExecutor.StaleFrameStep(stale, 3, acted: true, digestChanged: true);
            Assert.False(rebuild);
            Assert.Equal(0, stale);
        }
    }

    [Fact]
    public void StaleFrame_FrozenScene_RebuildsAtLimit()
    {
        int stale = 0;
        (stale, bool r1) = PageActionExecutor.StaleFrameStep(stale, 3, acted: true, digestChanged: false);
        (stale, bool r2) = PageActionExecutor.StaleFrameStep(stale, 3, acted: true, digestChanged: false);
        Assert.False(r1);
        Assert.False(r2);
        (stale, bool r3) = PageActionExecutor.StaleFrameStep(stale, 3, acted: true, digestChanged: false);
        Assert.True(r3);
        Assert.Equal(3, stale);
    }

    [Fact]
    public void StaleFrame_ActedButChanged_ResetsCounter()
    {
        (int stale, _) = PageActionExecutor.StaleFrameStep(0, 3, acted: true, digestChanged: false);
        (stale, _) = PageActionExecutor.StaleFrameStep(stale, 3, acted: true, digestChanged: false);
        Assert.Equal(2, stale);
        (stale, bool rebuild) = PageActionExecutor.StaleFrameStep(stale, 3, acted: true, digestChanged: true);
        Assert.False(rebuild);
        Assert.Equal(0, stale);
    }

    [Fact]
    public void Compile_ForwardGoto_Succeeds()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] }, "result": { "anchors": ["完成"] } },
          "start_steps": [
            { "action": "goto_if", "goto_if": { "page": "result", "label": "skip" } },
            { "action": "wait", "wait_ms": 100 },
            { "action": "click_at", "label": "skip", "at_pct": [0.5, 0.5] }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("result", result.Plan!.StartSteps[0].GotoIf!.Page);
        Assert.Equal("skip", result.Plan.StartSteps[2].Label);
    }

    [Fact]
    public void Compile_DuplicateLabel_Fails()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "wait", "label": "dup", "wait_ms": 100 },
            { "action": "wait", "label": "dup", "wait_ms": 100 }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("label 重复"));
    }

    [Fact]
    public void Compile_BackwardGoto_Fails()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "wait", "label": "back", "wait_ms": 100 },
            { "action": "goto_if", "goto_if": { "page": "home", "label": "back" } }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("只允许向前跳转"));
    }

    [Fact]
    public void Compile_MissingGotoTarget_Fails()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "goto_if", "goto_if": { "page": "home", "label": "nowhere" } }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("goto_if.label 不存在"));
    }

    [Fact]
    public void Compile_GotoUnknownPage_Fails()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "goto_if", "goto_if": { "page": "ghost", "label": "x" } },
            { "action": "wait", "label": "x", "wait_ms": 100 }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("goto_if.page 页面不存在"));
    }

    [Fact]
    public void ShouldGoto_MatchesRecognizedPage()
    {
        GotoIfRule rule = new() { Page = "result", Label = "skip" };

        Assert.True(PageActionExecutor.ShouldGoto(rule, "result"));
        Assert.False(PageActionExecutor.ShouldGoto(rule, "home"));
        Assert.False(PageActionExecutor.ShouldGoto(rule, null));
        Assert.False(PageActionExecutor.ShouldGoto(null, "result"));
    }

    [Fact]
    public void Compile_CallAgent_Succeeds()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "wait", "wait_ms": 100 },
            { "action": "call_agent", "reason": "需要人工判定", "prompt": "读段位返回JSON", "include_snapshot": true, "once": true }
          ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("需要人工判定", result.Plan!.StartSteps[1].Reason);
        Assert.Equal("读段位返回JSON", result.Plan.StartSteps[1].Prompt);
        Assert.True(result.Plan.StartSteps[1].IncludeSnapshot);
        Assert.True(result.Plan.StartSteps[1].Once);
    }

    [Fact]
    public void Compile_ReasonOnWrongAction_Fails()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "wait", "wait_ms": 100, "reason": "x" } ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("reason 仅支持 call_agent"));
    }

    [Fact]
    public void Compile_IncludeSnapshotOnWrongAction_Fails()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "wait", "wait_ms": 100, "include_snapshot": true } ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("include_snapshot 仅支持 call_agent"));
    }

    [Fact]
    public void Compile_PromptOnWrongAction_Fails()
    {
        const string plan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [ { "action": "wait", "wait_ms": 100, "prompt": "x" } ]
        }
        """;
        PageActionCompileResult result = PageActionCompiler.Compile(plan);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("prompt 仅支持 call_agent"));
    }

    [Fact]
    public void PageActionJson_IncludesAgentRequest()
    {
        AgentRequest req = new("需要判定", "读段位返回JSON", "start_steps", 1, "event_list",
            [new AgentOcrLine("继续", 0.99, 10, 20, 30, 40)],
            "build/call-agent.bmp", null, ["wait", "click_at"]);
        PageActionResult result = new(false, 0, [], "agent_requested", null, req);

        string json = McpServer.PageActionJson(result);

        Assert.Contains("\"status\":\"agent_requested\"", json);
        Assert.Contains("\"reason\":\"需要判定\"", json);
        Assert.Contains("\"prompt\":\"读段位返回JSON\"", json);
        Assert.Contains("\"step_index\":1", json);
        Assert.Contains("\"page\":\"event_list\"", json);
        Assert.Contains("\"snapshot\":\"build/call-agent.bmp\"", json);
        Assert.Contains("\"text\":\"继续\"", json);
        Assert.Contains("\"prior_steps\":[\"wait\",\"click_at\"]", json);
    }
}
