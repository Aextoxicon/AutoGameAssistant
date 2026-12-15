using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Mcp;

namespace AutoGameAssistant.Tests;

public class McpTests
{
    private static OcrLine Line(string text, double x, double y, double w, double h) =>
        new("screen", text, 0.9, new OcrBox(text, x, y, w, h));

    [Fact]
    public void AnchorPct_FindsCjkSpacedText()
    {
        var lines = new List<OcrLine> { Line("做 好 准 备", 100, 200, 50, 20) };
        (double Cx, double Cy)? pct = McpTools.AnchorPct(lines, "做好准备", 800, 600);
        Assert.NotNull(pct);
        Assert.Equal(0.15625, pct!.Value.Cx, 4);
        Assert.Equal(0.35, pct.Value.Cy, 4);
    }

    [Fact]
    public void AnchorPct_MatchesMixedCjkAsciiWithSpaces()
    {
        var lines = new List<OcrLine> { Line("稍 后 0 看", 300, 400, 60, 20) };
        (double Cx, double Cy)? pct = McpTools.AnchorPct(lines, "稍后查看", 800, 600);
        Assert.NotNull(pct);
        Assert.Equal(0.4125, pct!.Value.Cx, 4);
    }

    [Fact]
    public void AnchorPct_MatchesUniqueSubstring()
    {
        var lines = new List<OcrLine> { Line("TOU 〔 u", 500, 300, 80, 20) };
        (double Cx, double Cy)? pct = McpTools.AnchorPct(lines, "TOU", 800, 600);
        Assert.NotNull(pct);
        Assert.Equal(0.675, pct!.Value.Cx, 4);
    }

    [Fact]
    public void AnchorPct_RejectsAmbiguousSubstring()
    {
        var lines = new List<OcrLine>
        {
            Line("确定并退出", 100, 100, 60, 20),
            Line("确定取消", 100, 140, 60, 20)
        };
        Assert.Null(McpTools.AnchorPct(lines, "确定", 800, 600));
    }

    [Fact]
    public void AnchorPct_SingleCharMatchesOcrMisread()
    {
        var lines = new List<OcrLine> { Line("继 体", 600, 400, 40, 20) };
        (double Cx, double Cy)? pct = McpTools.AnchorPct(lines, "继", 800, 600);
        Assert.NotNull(pct);
        Assert.Equal(0.775, pct!.Value.Cx, 4);
    }

    [Fact]
    public void AnchorPct_SingleCharRejectsAmbiguous()
    {
        var lines = new List<OcrLine>
        {
            Line("继体", 100, 100, 40, 20),
            Line("继先", 100, 140, 40, 20)
        };
        Assert.Null(McpTools.AnchorPct(lines, "继", 800, 600));
    }

    [Fact]
    public void PickFromFrame_ReturnsPctAndHsv()
    {
        RoiFrame frame = SolidFrame(20, 20, 255, 0, 0);
        PickOutcome? pick = McpTools.PickFromFrame(frame, 10, 10, 3);
        Assert.NotNull(pick);
        Assert.Equal(4, pick!.Pct.Length);
        Assert.Equal(0.35, pick.Pct[0], 4);
        Assert.True(pick.Sample.Samples > 0);
        Assert.True(pick.Sample.Ratio > 0.9);
    }

    [Fact]
    public void PickFromFrame_NullOnEmptyFrame()
    {
        RoiFrame empty = new("screen", 0, ReadOnlyMemory<byte>.Empty, 0, 0, 0);
        Assert.Null(McpTools.PickFromFrame(empty, 5, 5, 3));
    }

    private static RoiFrame SolidFrame(int w, int h, byte r, byte g, byte b)
    {
        byte[] bytes = new byte[w * h * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = b;
            bytes[i + 1] = g;
            bytes[i + 2] = r;
            bytes[i + 3] = 255;
        }

        return new RoiFrame("screen", 0, bytes, w, h, w * 4);
    }

    [Fact]
    public void AnchorPct_ReturnsNullWhenMissing()
    {
        var lines = new List<OcrLine> { Line("做 好 准 备", 100, 200, 50, 20) };
        Assert.Null(McpTools.AnchorPct(lines, "不存在", 800, 600));
    }

    [Fact]
    public void AnchorPct_ReturnsNullForEmptyAnchorOrZeroSize()
    {
        var lines = new List<OcrLine> { Line("继续", 0, 0, 10, 10) };
        Assert.Null(McpTools.AnchorPct(lines, "", 800, 600));
        Assert.Null(McpTools.AnchorPct(lines, "继续", 0, 600));
    }

    [Theory]
    [InlineData("叵 ] 〔 二 ] 〔 0 匚 ] 国")]
    [InlineData("刁 叭 ·")]
    [InlineData("》 0 在 255 @@ 7Z759")]
    [InlineData("A")]
    public void OcrNoise_DropsSymbolHeavyAndSingleLetterLines(string text)
    {
        Assert.True(OcrNoise.IsNoise(text));
    }

    [Theory]
    [InlineData("进 行 生 涯 模 式")]
    [InlineData("蓝色线路为 当前所选路线")]
    [InlineData("77")]
    [InlineData("IOO%")]
    [InlineData("TOUCHDRIVE")]
    [InlineData("TOL4 彬 下")]
    public void OcrNoise_KeepsAnchorAndReadoutLines(string text)
    {
        Assert.False(OcrNoise.IsNoise(text));
    }

    [Fact]
    public void AnchorPct_FuzzyMatchesSingleCharTypo()
    {
        var lines = new List<OcrLine> { Line("进 行 生 涯 模 贰", 100, 200, 50, 20) };
        (double Cx, double Cy)? pct = McpTools.AnchorPct(lines, "进行生涯模式", 800, 600);
        Assert.NotNull(pct);
        Assert.Equal(0.15625, pct!.Value.Cx, 4);
    }

    [Fact]
    public void AnchorPct_FuzzyRejectsAmbiguousTie()
    {
        var lines = new List<OcrLine>
        {
            Line("进 行 生 涯 模 贰", 100, 200, 50, 20),
            Line("进 行 生 涯 模 叁", 300, 200, 50, 20),
        };
        Assert.Null(McpTools.AnchorPct(lines, "进行生涯模式", 800, 600));
    }

    [Fact]
    public void AnchorPct_FuzzyRejectsDistanceAboveOne()
    {
        var lines = new List<OcrLine> { Line("进 行 生 死 模 段", 100, 200, 50, 20) };
        Assert.Null(McpTools.AnchorPct(lines, "进行生涯模式", 800, 600));
    }

    [Fact]
    public void AnchorPct_FuzzySkipsShortAnchor()
    {
        var lines = new List<OcrLine> { Line("开 战", 100, 200, 50, 20) };
        Assert.Null(McpTools.AnchorPct(lines, "开始", 800, 600));
    }

    [Fact]
    public void AnchorPct_ExactPreferredOverFuzzy()
    {
        var lines = new List<OcrLine>
        {
            Line("进 行 生 涯 模 贰", 100, 200, 50, 20),
            Line("进 行 生 涯 模 式", 400, 300, 50, 20),
        };
        (double Cx, double Cy)? pct = McpTools.AnchorPct(lines, "进行生涯模式", 800, 600);
        Assert.NotNull(pct);
        Assert.Equal(425.0 / 800.0, pct!.Value.Cx, 4);
    }

    [Fact]
    public void ClickAt_SendsScreenClick()
    {
        var injector = new McpInjector();
        var probe = new McpProbe { ScreenX = 500, ScreenY = 400 };
        bool ok = McpTools.ClickAt(new IntPtr(1), 0.5, 0.5, probe, injector, out int sx, out int sy, out string err);
        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Equal(500, sx);
        Assert.Equal(400, sy);
        Assert.Equal((500, 400), injector.LastClick);
        Assert.Equal((0.5, 0.5), probe.LastPct);
    }

    [Fact]
    public void ClickAt_FailsWhenPointConversionFails()
    {
        var probe = new McpProbe { AllowPoint = false };
        bool ok = McpTools.ClickAt(new IntPtr(1), 0.5, 0.5, probe, new McpInjector(), out _, out _, out string err);
        Assert.False(ok);
        Assert.Contains("转屏幕坐标", err);
    }

    [Fact]
    public void ClickAt_FailsWhenSendFails()
    {
        var injector = new McpInjector { AcceptClick = false };
        bool ok = McpTools.ClickAt(new IntPtr(1), 0.5, 0.5, new McpProbe { ScreenX = 1, ScreenY = 1 },
            injector, out _, out _, out string err);
        Assert.False(ok);
        Assert.Contains("SendInput点击失败", err);
    }

    [Fact]
    public void DragAt_SendsBothEndpoints()
    {
        var injector = new McpInjector();
        var probe = new DragMcpProbe();
        bool ok = McpTools.DragAt(new IntPtr(1), 0.8, 0.5, 0.3, 0.5, 300,
            probe, injector, out int sx1, out int sy1, out int sx2, out int sy2, out string err);

        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Equal((800, 500, 300, 500, 300), injector.LastDrag!.Value);
        Assert.Equal((800, 500), (sx1, sy1));
        Assert.Equal((300, 500), (sx2, sy2));
        Assert.Equal((0.8, 0.5), probe.Points[0]);
        Assert.Equal((0.3, 0.5), probe.Points[1]);
    }

    [Fact]
    public void DragAt_FailsWhenPointConversionFails()
    {
        var probe = new DragMcpProbe { AllowPoint = false };
        bool ok = McpTools.DragAt(new IntPtr(1), 0.8, 0.5, 0.3, 0.5, 300,
            probe, new McpInjector(), out _, out _, out _, out _, out string err);
        Assert.False(ok);
        Assert.Contains("转屏幕坐标", err);
    }

    [Fact]
    public void DragAt_FailsWhenSendFails()
    {
        var injector = new McpInjector { AcceptDrag = false };
        bool ok = McpTools.DragAt(new IntPtr(1), 0.8, 0.5, 0.3, 0.5, 300,
            new DragMcpProbe(), injector, out _, out _, out _, out _, out string err);
        Assert.False(ok);
        Assert.Contains("SendInput拖动失败", err);
    }

    [Fact]
    public void PressKey_MapsVerbThroughKeyMap()
    {
        var injector = new McpInjector();
        var keyMap = new Dictionary<string, string> { ["confirm"] = "E" };
        bool ok = McpTools.PressKey(new IntPtr(1), "confirm", keyMap, injector, 1, out string err);
        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Equal(0x45, injector.LastVk); // E
    }

    [Fact]
    public void PressKey_SendsSingleCharVerbDirectly()
    {
        var injector = new McpInjector();
        bool ok = McpTools.PressKey(new IntPtr(1), "E", null, injector, 1, out _);
        Assert.True(ok);
        Assert.Equal(0x45, injector.LastVk);
    }

    [Fact]
    public void PressKey_TimesRepeatsNormalKey()
    {
        var injector = new McpInjector();
        bool ok = McpTools.PressKey(new IntPtr(1), "Space", null, injector, 2, out string err);

        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Equal(2, injector.SendCount);
        Assert.Equal(0x20, injector.LastVk);
    }

    [Fact]
    public void PressKey_HoldMsReachesInjector()
    {
        var injector = new McpInjector();
        bool ok = McpTools.PressKey(new IntPtr(1), "W", null, injector, 1, out _, 1200);

        Assert.True(ok);
        Assert.Equal(0x57, injector.LastVk);
        Assert.Equal(1200, injector.LastHoldMs);
    }

    [Fact]
    public void PressKey_MiddleClickUsesMiddleButton()
    {
        var injector = new McpInjector();
        bool ok = McpTools.PressKey(new IntPtr(1), "MButton", null, injector, 1, out string err);

        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Equal(1, injector.MiddleClicks);
        Assert.Null(injector.LastVk);
    }

    [Fact]
    public void PressKey_ComboUsesSendHeld()
    {
        var injector = new McpInjector();
        bool ok = McpTools.PressKey(new IntPtr(1), "Shift+W", null, injector, 1, out string err, 900);

        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Null(injector.LastVk);
        Assert.Equal(("16,87", 900), injector.LastHeld);
    }

    [Fact]
    public void PressKey_DefaultHoldMsIsTap()
    {
        var injector = new McpInjector();
        bool ok = McpTools.PressKey(new IntPtr(1), "W", null, injector, 1, out _);

        Assert.True(ok);
        Assert.Equal(20, injector.LastHoldMs);
    }

    [Fact]
    public void MouseMove_SendsDelta()
    {
        var injector = new McpInjector();
        bool ok = McpTools.MouseMove(new IntPtr(1), 120, -35, injector, out string err);

        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Equal((120, -35), injector.LastMouseMove);
    }

    [Fact]
    public void MouseMove_RejectsZeroDelta()
    {
        var injector = new McpInjector();
        bool ok = McpTools.MouseMove(new IntPtr(1), 0, 0, injector, out string err);

        Assert.False(ok);
        Assert.Contains("非零", err);
        Assert.Null(injector.LastMouseMove);
    }

    [Fact]
    public void MouseMove_FailsWhenSendFails()
    {
        var injector = new McpInjector { AcceptMouseMove = false };
        bool ok = McpTools.MouseMove(new IntPtr(1), 10, 0, injector, out string err);

        Assert.False(ok);
        Assert.Contains("鼠标移动失败", err);
    }

    [Fact]
    public void PressKey_FailsOnUnparseableKey()
    {
        var keyMap = new Dictionary<string, string> { ["confirm"] = "XX" };
        bool ok = McpTools.PressKey(new IntPtr(1), "confirm", keyMap, new McpInjector(), 1, out string err);
        Assert.False(ok);
        Assert.Contains("无法解析", err);
    }

    [Fact]
    public void PressKey_FailsWhenSendFails()
    {
        var injector = new McpInjector { Accept = false };
        bool ok = McpTools.PressKey(new IntPtr(1), "E", null, injector, 1, out string err);
        Assert.False(ok);
        Assert.Contains("SendInput按键失败", err);
    }

    [Theory]
    [InlineData("WheelUp", 120)]
    [InlineData("WheelDown", -120)]
    public void PressKey_Wheel_SendsScroll(string verb, int delta)
    {
        var injector = new McpInjector();
        bool ok = McpTools.PressKey(new IntPtr(1), verb, null, injector, 3, out string err);
        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Null(injector.LastVk);
        Assert.Equal((delta, 3), injector.LastScroll);
    }

    [Fact]
    public void PressKey_WheelMappedThroughKeyMap()
    {
        var injector = new McpInjector();
        var keyMap = new Dictionary<string, string> { ["zoom_in"] = "WheelUp" };
        bool ok = McpTools.PressKey(new IntPtr(1), "zoom_in", keyMap, injector, 2, out _);
        Assert.True(ok);
        Assert.Equal((120, 2), injector.LastScroll);
    }

    [Fact]
    public void PressKey_WheelFailsWhenSendFails()
    {
        var injector = new McpInjector { AcceptScroll = false };
        bool ok = McpTools.PressKey(new IntPtr(1), "WheelUp", null, injector, 1, out string err);
        Assert.False(ok);
        Assert.Contains("SendInput滚轮失败", err);
    }

    [Fact]
    public void Handle_InitializeReturnsServerInfo()
    {
        string response = McpServer.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{}}");
        Assert.Contains("aga-mcp", response);
        Assert.Contains("protocolVersion", response);
    }

    [Fact]
    public void Handle_ToolsListContainsObserve()
    {
        string response = McpServer.Handle("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        Assert.Contains("aga_observe", response);
        Assert.Contains("snapshot", response);
        Assert.Contains("force_refresh", response);
        Assert.Contains("current_page", response);
        Assert.Contains("aga_click", response);
        Assert.Contains("aga_press", response);
        Assert.Contains("WheelUp", response);
        Assert.Contains("times", response);
        Assert.Contains("aga_pick", response);
        Assert.Contains("aga_run_plan", response);
        Assert.Contains("global_keys", response);
        Assert.Contains("start_steps", response);
        Assert.Contains("identity_pct", response);
    }

    [Fact]
    public void Handle_ToolsListPressSchemaDeclaresTimingBounds()
    {
        string response = McpServer.Handle("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        using JsonDocument document = JsonDocument.Parse(response);
        JsonElement tools = document.RootElement.GetProperty("result").GetProperty("tools");
        JsonElement press = tools.EnumerateArray().Single(x => x.GetProperty("name").GetString() == "aga_press");
        JsonElement properties = press.GetProperty("inputSchema").GetProperty("properties");

        JsonElement settle = properties.GetProperty("settle_ms");
        Assert.Equal(0, settle.GetProperty("minimum").GetInt32());
        Assert.Equal(10000, settle.GetProperty("maximum").GetInt32());
        Assert.Equal(0, settle.GetProperty("default").GetInt32());

        JsonElement wait = properties.GetProperty("wait_ms");
        Assert.Equal(0, wait.GetProperty("minimum").GetInt32());
        Assert.Equal(10000, wait.GetProperty("maximum").GetInt32());
        Assert.Equal(400, wait.GetProperty("default").GetInt32());
    }

    [Fact]
    public void Handle_RunPlanSchema_ExposesControlFlowFields()
    {
        string response = McpServer.Handle("{\"jsonrpc\":\"2.0\",\"id\":13,\"method\":\"tools/list\"}");
        using JsonDocument document = JsonDocument.Parse(response);
        JsonElement tools = document.RootElement.GetProperty("result").GetProperty("tools");
        JsonElement runPlan = tools.EnumerateArray().Single(x => x.GetProperty("name").GetString() == "aga_run_plan");
        List<JsonElement> stepSchemas = [];
        CollectStepSchemas(runPlan.GetProperty("inputSchema"), stepSchemas);

        Assert.Equal(3, stepSchemas.Count);
        foreach (JsonElement step in stepSchemas)
        {
            JsonElement properties = step.GetProperty("properties");
            string[] actions = properties.GetProperty("action").GetProperty("enum")
                .EnumerateArray().Select(x => x.GetString()!).ToArray();
            Assert.Contains("goto_if", actions);
            Assert.Contains("call_agent", actions);
            foreach (string field in new[] { "label", "goto_if", "reason", "prompt", "include_snapshot", "once" })
            {
                Assert.True(properties.TryGetProperty(field, out _), field);
            }
        }

        JsonElement gotoIf = stepSchemas[0].GetProperty("properties").GetProperty("goto_if");
        Assert.Equal(2, gotoIf.GetProperty("required").GetArrayLength());
    }

    private static void CollectStepSchemas(JsonElement node, List<JsonElement> found)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            if (node.TryGetProperty("properties", out JsonElement properties)
                && properties.TryGetProperty("action", out JsonElement action)
                && action.ValueKind == JsonValueKind.Object
                && action.TryGetProperty("enum", out _))
            {
                found.Add(node);
            }
            foreach (JsonProperty property in node.EnumerateObject())
            {
                CollectStepSchemas(property.Value, found);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in node.EnumerateArray())
            {
                CollectStepSchemas(item, found);
            }
        }
    }

    [Fact]
    public void Handle_UnknownMethodReturnsError()
    {
        string response = McpServer.Handle("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"nope\"}");
        Assert.Contains("-32601", response);
    }

    [Fact]
    public void Handle_ParseError()
    {
        string response = McpServer.Handle("not json");
        Assert.Contains("-32700", response);
    }

    [Fact]
    public void Handle_NotificationHasNoResponse()
    {
        string response = McpServer.Handle("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\",\"params\":{}}");
        Assert.Equal("", response);
    }

    [Fact]
    public void Handle_ObserveMissingWindowReturnsError()
    {
        string response = McpServer.Handle(
            "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"aga_observe\",\"arguments\":{}}}");
        Assert.Contains("缺少 window", response);
        Assert.Contains("isError", response);
    }

    [Fact]
    public void Handle_ToolThrows_ReturnsErrorInsteadOfCrashing()
    {
        // 非法nomination会在解析时抛异常，不能让它带崩整个server
        string response = McpServer.Handle(
            "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"aga_compile\","
            + "\"arguments\":{\"window\":\"x\",\"source\":\"y\",\"nomination\":\"{bad\"}}}");

        Assert.Contains("nomination JSON 无法解析", response);
        Assert.Contains("isError", response);
    }

    [Fact]
    public void CliParsesMcpFlag()
    {
        CliOptions options = Cli.Parse(["--mcp"]);
        Assert.True(options.Mcp);
    }

    [Fact]
    public void CompileFromLines_DefaultMerge_PreservesBaseline()
    {
        string root = CreateTempSource(out string source);
        try
        {
            NominationDraft draft = Draft(("select game", "SELECT GAME"));
            OcrLine line = Line("SELECT GAME", 384, 540, 192, 54);

            CompileOutcome outcome = McpTools.CompileFromLines(source, draft, [line], 1920, 1080, null, false);

            Assert.True(outcome.Success, string.Join("; ", outcome.Errors));
            Assert.NotNull(outcome.Path);
            Assert.Empty(outcome.Unresolved);
            LoadResult load = ConfigLoader.Load(outcome.Path!);
            Assert.True(load.Success, string.Join("; ", load.Errors));
            Assert.Equal(3, load.Config!.SemanticTable.Count);
            Assert.Contains(load.Config.SemanticTable, x => x.Id == "enemy_hp_bar");
            Assert.Equal(3, load.Config.CoordinateTable.Rois.Count);
            Assert.Equal(3, load.Config.Loop.Count);
            Assert.Empty(ConfigValidator.Validate(load.Config));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CompileFromLines_VerbAndLoop_WritesChainedIr()
    {
        string root = CreateTempSource(out string source);
        try
        {
            NominationDraft draft = Draft(
                ("career", "进行生涯模式", "confirm", "enter"),
                ("claim", "领取奖励", "dodge", "claim"));
            OcrLine[] lines =
            [
                Line("进行生涯模式", 384, 540, 192, 54),
                Line("领取奖励", 384, 200, 192, 54)
            ];

            CompileOutcome outcome = McpTools.CompileFromLines(source, draft, lines, 1920, 1080, null, false);

            Assert.True(outcome.Success, string.Join("; ", outcome.Errors));
            LoadResult load = ConfigLoader.Load(outcome.Path!);
            Assert.True(load.Success, string.Join("; ", load.Errors));
            Assert.Equal(4, load.Config!.Loop.Count);
            Assert.Equal(["navigate", "combat_react", "enter", "claim"], load.Config.Loop.Select(x => x.Id));
            Assert.Equal("combat_react", load.Config.Loop[0].Branches[^2].Next);
            Assert.Equal("claim", load.Config.Loop[2].Branches[^2].Next);
            Assert.Contains(load.Config.Loop[3].Branches, x => x.Do == "dodge");
            Assert.Empty(ConfigValidator.Validate(load.Config));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CompileFromLines_Replace_DropsBaseline()
    {
        string root = CreateTempSource(out string source);
        try
        {
            NominationDraft draft = Draft(("select game", "SELECT GAME"));
            OcrLine line = Line("SELECT GAME", 384, 540, 192, 54);

            CompileOutcome outcome = McpTools.CompileFromLines(
                source, draft, [line], 1920, 1080, null, false, "replace");

            Assert.True(outcome.Success, string.Join("; ", outcome.Errors));
            LoadResult load = ConfigLoader.Load(outcome.Path!);
            Assert.Single(load.Config!.SemanticTable);
            Assert.Single(load.Config.CoordinateTable.Rois);
            Assert.Single(load.Config.Loop);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CompileFromLines_Loops_ReplacesOnlyNamedLoop()
    {
        string root = CreateTempSource(out string source);
        try
        {
            NominationDraft draft = Draft(("select game", "SELECT GAME", "confirm", "navigate"));
            OcrLine line = Line("SELECT GAME", 384, 540, 192, 54);

            CompileOutcome outcome = McpTools.CompileFromLines(
                source, draft, [line], 1920, 1080, null, false, "loops");

            Assert.True(outcome.Success, string.Join("; ", outcome.Errors));
            LoadResult load = ConfigLoader.Load(outcome.Path!);
            Assert.Equal(["navigate", "combat_react"], load.Config!.Loop.Select(x => x.Id));
            Assert.Contains(load.Config.Loop[0].Branches, x => x.When == "select_game");
            Assert.Equal(3, load.Config.SemanticTable.Count);
            Assert.Contains(load.Config.SemanticTable, x => x.Id == "red_flash");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CompileFromLines_InvalidMode_Fails()
    {
        string root = CreateTempSource(out string source);
        try
        {
            NominationDraft draft = Draft(("select game", "SELECT GAME"));
            OcrLine line = Line("SELECT GAME", 384, 540, 192, 54);

            CompileOutcome outcome = McpTools.CompileFromLines(
                source, draft, [line], 1920, 1080, null, false, "invalid");

            Assert.False(outcome.Success);
            Assert.Contains(outcome.Errors, x => x.Contains("mode"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CompileFromLines_NoAnchorHit_Fails()
    {
        string root = CreateTempSource(out string source);
        try
        {
            NominationDraft draft = Draft(("unlock banner", "保证解锁"));

            CompileOutcome outcome = McpTools.CompileFromLines(source, draft, [], 1920, 1080, null, false);

            Assert.False(outcome.Success);
            Assert.Contains(outcome.Errors, x => x.Contains("没有命中任何锚点"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CompileFromLines_PartialHit_ReportsUnresolvedButCompiles()
    {
        string root = CreateTempSource(out string source);
        try
        {
            NominationDraft draft = Draft(
                ("select game", "SELECT GAME"),
                ("unlock banner", "RACE COMPLETE"));
            OcrLine[] lines = [Line("SELECT GAME", 384, 540, 192, 54)];

            CompileOutcome outcome = McpTools.CompileFromLines(source, draft, lines, 1920, 1080, null, false);

            Assert.True(outcome.Success, string.Join("; ", outcome.Errors));
            Assert.Single(outcome.Unresolved);
            Assert.Equal("RACE COMPLETE", outcome.Unresolved[0].AnchorText);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CompileFromLines_MissingSource_Fails()
    {
        NominationDraft draft = Draft(("select game", "SELECT GAME"));
        OcrLine line = Line("SELECT GAME", 384, 540, 192, 54);

        CompileOutcome outcome = McpTools.CompileFromLines(
            "/no/such/game.example.json", draft, [line], 1920, 1080, null, false);

        Assert.False(outcome.Success);
        Assert.NotEmpty(outcome.Errors);
    }

    [Fact]
    public void Handle_CompileSchema_ExposesVerbAndLoop()
    {
        string response = McpServer.Handle("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/list\"}");

        Assert.Contains("aga_compile", response);
        Assert.Contains("动作verb,缺省confirm", response);
        Assert.Contains("环id,相同值的连续步骤归为一环", response);
        Assert.Contains("\"mode\"", response);
        Assert.Contains("\"default\":\"merge\"", response);
        Assert.Contains("\"loops\"", response);
    }

    [Fact]
    public void Handle_CompileMissingWindowSource_ReturnsError()
    {
        string response = McpServer.Handle(
            "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"tools/call\",\"params\":{\"name\":\"aga_compile\",\"arguments\":{}}}");
        Assert.Contains("缺少 window/source", response);
        Assert.Contains("isError", response);
    }

    [Fact]
    public void Handle_CompileMissingDraft_ReturnsError()
    {
        string response = McpServer.Handle(
            "{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"tools/call\",\"params\":{\"name\":\"aga_compile\",\"arguments\":{\"window\":\"W\",\"source\":\"c.json\"}}}");
        Assert.Contains("缺少 nomination JSON 或 steps", response);
        Assert.Contains("isError", response);
    }

    [Fact]
    public void Handle_CompileWindowNotFound_ReturnsError()
    {
        string response = McpServer.Handle(
            "{\"jsonrpc\":\"2.0\",\"id\":12,\"method\":\"tools/call\",\"params\":{\"name\":\"aga_compile\",\"arguments\":{\"window\":\"不存在窗口xyz\",\"source\":\"c.json\",\"steps\":[{\"name\":\"a\",\"anchor\":\"b\"}]}}}");
        Assert.Contains("窗口未找到", response);
        Assert.Contains("isError", response);
    }

    private static string CreateTempSource(out string source)
    {
        string root = Path.Combine(Path.GetTempPath(), "aga-mcp-" + Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(root, "config");
        Directory.CreateDirectory(dir);
        source = Path.Combine(dir, ConfigInitializer.ExampleName);
        File.Copy(FindRepoExample(), source);
        return root;
    }

    private static string FindRepoExample()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", ConfigInitializer.ExampleName);
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"找不到 {ConfigInitializer.ExampleName}");
    }

    private static NominationDraft Draft(params (string Name, string Anchor)[] steps) =>
        Draft([.. steps.Select(x => (x.Name, x.Anchor, "", ""))]);

    private static NominationDraft Draft(
        params (string Name, string Anchor, string Verb, string Loop)[] steps)
    {
        List<NominationStep> list = [];
        for (int i = 0; i < steps.Length; i++)
        {
            list.Add(new NominationStep
            {
                Order = i + 1,
                Name = steps[i].Name,
                AnchorText = steps[i].Anchor,
                Verb = steps[i].Verb,
                Loop = steps[i].Loop,
                Confidence = NominationConfidence.High
            });
        }
        return new NominationDraft { GameId = "g", Steps = list };
    }

    private sealed class McpInjector : IKeyInjector
    {
        public bool Accept { get; init; } = true;
        public bool AcceptClick { get; init; } = true;
        public bool AcceptScroll { get; init; } = true;
        public bool AcceptDrag { get; init; } = true;
        public bool AcceptMouseMove { get; init; } = true;
        public bool Available => true;
        public (int X, int Y)? LastClick { get; private set; }
        public (int X1, int Y1, int X2, int Y2, int Ms)? LastDrag { get; private set; }
        public (int Dx, int Dy)? LastMouseMove { get; private set; }
        public (string Vks, int HoldMs)? LastHeld { get; private set; }
        public int? LastVk { get; private set; }
        public int? LastHoldMs { get; private set; }
        public int SendCount { get; private set; }
        public (int Delta, int Times)? LastScroll { get; private set; }
        public bool Send(int vk, int holdMs, int burst)
        {
            LastVk = vk;
            LastHoldMs = holdMs;
            SendCount++;
            return Accept;
        }

        public bool SendClick(int screenX, int screenY)
        {
            LastClick = (screenX, screenY);
            return AcceptClick;
        }

        public bool SendScroll(int delta, int times)
        {
            LastScroll = (delta, times);
            return AcceptScroll;
        }

        public bool SendDrag(int x1, int y1, int x2, int y2, int ms)
        {
            LastDrag = (x1, y1, x2, y2, ms);
            return AcceptDrag;
        }

        public bool SendMouseMove(int dx, int dy)
        {
            LastMouseMove = (dx, dy);
            return AcceptMouseMove;
        }

        public bool SendHeld(int[] vks, int holdMs)
        {
            LastHeld = (string.Join(",", vks), holdMs);
            return true;
        }

        public int MiddleClicks { get; private set; }

        public bool SendMiddleClick()
        {
            MiddleClicks++;
            return Accept;
        }
    }

    private sealed class DragMcpProbe : IFocusProbe
    {
        public bool AllowPoint { get; init; } = true;
        public List<(double X, double Y)> Points { get; } = [];
        public bool IsAlive(IntPtr target) => true;
        public bool IsForeground(IntPtr target) => true;
        public bool IsHeld(int vk) => false;

        public bool TryClientPoint(IntPtr target, double pctX, double pctY, out int screenX, out int screenY)
        {
            Points.Add((pctX, pctY));
            screenX = (int)(pctX * 1000);
            screenY = (int)(pctY * 1000);
            return AllowPoint;
        }
    }

    private sealed class McpProbe : IFocusProbe
    {
        public bool AllowPoint { get; init; } = true;
        public int ScreenX { get; init; }
        public int ScreenY { get; init; }
        public (double X, double Y)? LastPct { get; private set; }
        public bool IsAlive(IntPtr target) => true;
        public bool IsForeground(IntPtr target) => true;
        public bool IsHeld(int vk) => false;

        public bool TryClientPoint(IntPtr target, double pctX, double pctY, out int screenX, out int screenY)
        {
            LastPct = (pctX, pctY);
            screenX = ScreenX;
            screenY = ScreenY;
            return AllowPoint;
        }
    }
}
