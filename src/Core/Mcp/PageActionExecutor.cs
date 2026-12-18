using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Exec.Vision;
using AutoGameAssistant.Core.Runtime;
using AutoGameAssistant.Core.Spatial;

namespace AutoGameAssistant.Core.Mcp;

public sealed record PageActionItem(int Iteration, string Title, string Status);

public sealed record PageActionResult(
    bool Success,
    int Iterations,
    IReadOnlyList<PageActionItem> Items,
    string Stopped,
    string? Error = null,
    AgentRequest? AgentRequest = null);

internal enum PageStepStatus
{
    Continue,
    SkipIteration,
    Stop,
    Failed
}

public sealed class PageActionExecutor
{
    private GlobalClickTracker? _globals;
    private GlobalPixelTracker? _globalPixels;
    private GlobalKeyTracker? _globalKeys;
    // capture_label存下的标签名，供后续click_label使用
    private string? _label;
    // call_agent挂起点交付的现场包，Run()据此覆盖终止状态
    private AgentRequest? _agentRequest;
    // once=true的call_agent已触发过的标识(path#index)，避免loop内每轮挂起
    private HashSet<string> _agentFired = new(StringComparer.Ordinal);
    // 断点续跑:写断点位置与恢复参数,step成功后落盘
    private CheckpointOptions? _checkpoint;
    private int _checkpointIteration;
    private string _checkpointPage = "";

    public PageActionResult Run(PageActionPlan plan, string goOnPath = GoOnStart, int goOnIndex = 0,
        CheckpointOptions? checkpoint = null)
    {
        using GlobalHotkey hotkey = new();
        PageActionResult result = RunCore(plan, hotkey, goOnPath, goOnIndex, checkpoint);
        // call_agent走到挂起点时带着现场包覆盖终止状态，运行期仍零模型
        return _agentRequest is null
            ? result
            : result with { Success = false, Stopped = "agent_requested", AgentRequest = _agentRequest };
    }

    public const string GoOnStart = "start_steps";
    public const string GoOnLoop = "loop.steps";

    private PageActionResult RunCore(PageActionPlan plan, GlobalHotkey hotkey, string goOnPath, int goOnIndex,
        CheckpointOptions? checkpoint)
    {
        _checkpoint = checkpoint;
        _checkpointIteration = 1;
        _checkpointPage = "";
        _globals = new GlobalClickTracker(plan.GlobalClicks.Count);
        _globalPixels = new GlobalPixelTracker(plan.GlobalPixels.Count);
        _globalKeys = new GlobalKeyTracker(plan.GlobalKeys.Count);
        _label = null;
        _agentRequest = null;
        _agentFired = new HashSet<string>(StringComparer.Ordinal);
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(plan.Window);
        if (hwnd == IntPtr.Zero)
        {
            return Fail(plan.Window, "window_not_found", 0, [], "窗口未找到");
        }
        if (!WindowFinder.TryActivate(hwnd))
        {
            return Fail(plan.Window, "focus_failed", 0, [], "窗口切不到前台");
        }

        int startAt = goOnPath == GoOnStart ? goOnIndex : 0;
        int loopStart = 1;
        int loopStepStart = 0;
        if (checkpoint?.ResumeSection is { Length: > 0 } resumeSection)
        {
            // 落点校验:写断点时的页面与当前OCR不一致就退回从头,避免场景漂移后硬续
            ObserveOutcome? resumeObs = McpTools.ObserveWindow(plan.Window, null);
            string? currentPage = resumeObs is null ? null : Recognize(plan, resumeObs.Lines);
            if (resumeSection == PlanCheckpoint.SectionStart)
            {
                startAt = checkpoint.ResumeStepIndex;
            }
            else if (currentPage is not null && currentPage == checkpoint.ResumePage)
            {
                // start_steps已跑完,跳过;loop从断点轮次与步序续
                startAt = plan.StartSteps.Count;
                loopStart = Math.Max(1, checkpoint.ResumeIteration);
                loopStepStart = checkpoint.ResumeStepIndex;
            }
            // 页面不匹配:startAt保持原语义,重跑start_steps重新进页
        }

        var injector = new Win32KeyInjector(emergencyCheck: () => hotkey.Triggered);
        if (hotkey.Registered && Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1")
        {
            Console.WriteLine("HOTKEY F12 registered (global)");
        }
        if (!RunSteps(plan, plan.StartSteps, "start_steps", hwnd, injector, out PageStepStatus startStatus, out string error,
                startAt))
        {
            return Fail(plan.Window, "start_failed", 0, [], error);
        }
        if (startStatus == PageStepStatus.Stop) { return new PageActionResult(true, 0, [], "stopped_by_anchor"); }
        if (plan.Loop is null) { return new PageActionResult(true, 0, [], "completed"); }

        WriteCheckpoint(PlanCheckpoint.SectionLoop, 0);
        List<PageActionItem> items = [];
        HashSet<string> visited = new(StringComparer.Ordinal);
        string first = "";
        string stopped = "max_iterations";
        bool wrapped = false;
        int newSinceWrap = 0;
        int iterations = 0;
        for (int i = loopStart; i <= plan.Loop.MaxIterations; i++)
        {
            _checkpointIteration = i;
            if (!WaitForPage(plan, hwnd, injector, plan.Loop.Page, out error))
            {
                return Fail(plan.Window, "page_lost", iterations, items, error);
            }
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { return Fail(plan.Window, "capture_failed", iterations, items, CaptureError()); }
            if (ApplyGlobals(plan, hwnd, injector, obs))
            {
                obs = McpTools.ObserveWindow(plan.Window, null);
                if (obs is null) { return Fail(plan.Window, "capture_failed", iterations, items, CaptureError()); }
            }
            iterations++;
            _checkpointPage = Recognize(plan, obs.Lines) ?? "";
            string fingerprint = Fingerprint(plan, plan.Loop.Page, obs.Lines, obs.W, obs.H);
            if (first.Length == 0) { first = fingerprint; }
            if (fingerprint == first)
            {
                if (wrapped && newSinceWrap == 0)
                {
                    stopped = "no_new_items";
                    break;
                }
                wrapped = true;
                newSinceWrap = 0;
            }

            if (visited.Add(fingerprint))
            {
                newSinceWrap++;
                int loopAt = i == loopStart ? loopStepStart : (goOnPath == GoOnLoop ? goOnIndex : 0);
                if (!RunSteps(plan, plan.Loop.Steps, "loop.steps", hwnd, injector, out PageStepStatus status, out error,
                        loopAt))
                {
                    items.Add(new PageActionItem(i, fingerprint, "failed"));
                    return Fail(plan.Window, "step_failed", iterations, items, error);
                }
                if (status == PageStepStatus.Stop)
                {
                    items.Add(new PageActionItem(i, fingerprint, "stopped"));
                    return new PageActionResult(true, iterations, items, "stopped_by_anchor");
                }
                items.Add(new PageActionItem(i, fingerprint, status == PageStepStatus.SkipIteration ? "skipped" : "completed"));
                WriteCheckpoint(PlanCheckpoint.SectionLoop, plan.Loop.Steps.Count);
            }
            if (i == plan.Loop.MaxIterations) { break; }
            if (plan.Loop.AdvanceSteps.Count > 0)
            {
                if (!RunSteps(plan, plan.Loop.AdvanceSteps, "loop.advance_steps", hwnd, injector, out PageStepStatus advanceStatus, out error)
                    || advanceStatus != PageStepStatus.Continue)
                {
                    return Fail(plan.Window, "advance_failed", iterations, items, error);
                }
            }
            else if (!McpTools.PressKey(hwnd, plan.Loop.NextKey, null, injector, 1, out error))
            {
                return Fail(plan.Window, "input_failed", iterations, items, error);
            }
            if (plan.Loop.RequireAdvanceChange
                && !WaitForFingerprintChange(plan, plan.Loop.Page, fingerprint,
                    () => McpTools.ObserveWindow(plan.Window, null),
                    () => { ApplyGlobals(plan, hwnd, injector, null); }, out error))
            {
                return Fail(plan.Window, "advance_failed", iterations, items, error);
            }
            Thread.Sleep(250);
        }

        if (plan.Loop.ReturnToStart && iterations > 1 && !ReturnToStart(plan, hwnd, injector, first, out error))
        {
            return Fail(plan.Window, "return_failed", iterations, items, error);
        }
        return new PageActionResult(true, iterations, items, stopped);
    }

    // 失败先落现场再返回，落盘失败不影响主流程
    private static PageActionResult Fail(string window, string code, int iterations, List<PageActionItem> items, string error)
    {
        PlanFailureDump.Save(window, $"{code}: {error}");
        return new PageActionResult(false, iterations, items, code, error);
    }

    // 每步成功后落断点,stepIndex为下一步起点
    private void WriteCheckpoint(string section, int stepIndex)
    {
        if (_checkpoint?.Path is null) { return; }
        new PlanCheckpoint(
            _checkpoint.PlanHash ?? "", section, stepIndex, _checkpointIteration,
            _checkpointPage, DateTimeOffset.Now.ToString("O"))
            .Save(_checkpoint.Path);
    }

    private static string CaptureError() =>
        WindowObservationService.LastOcrError is { } e ? $"捕获或OCR不可用（OCR: {e}）" : "捕获或OCR不可用";

    internal bool RunSteps(
        PageActionPlan plan,
        IReadOnlyList<PageActionStep> steps,
        string path,
        IntPtr hwnd,
        IKeyInjector injector,
        out PageStepStatus status,
        out string error,
        int startAt = 0)
    {
        error = "";
        status = PageStepStatus.Continue;
        int consecutiveFailures = 0;
        // goto_if只在同列表内跳转，label取首次出现位置；编译期已保证不重复且目标向前
        Dictionary<string, int> labels = new(StringComparer.Ordinal);
        for (int k = 0; k < steps.Count; k++)
        {
            string? label = steps[k].Label;
            if (!string.IsNullOrWhiteSpace(label) && !labels.ContainsKey(label)) { labels[label] = k; }
        }
        for (int i = startAt; i < steps.Count; i++)
        {
            PageActionStep step = steps[i];
            if (step.Action == "goto_if")
            {
                ObserveOutcome? gotoObs = McpTools.ObserveWindow(plan.Window, null);
                string? page = gotoObs is null ? null : Recognize(plan, gotoObs.Lines);
                if (ShouldGoto(step.GotoIf, page)
                    && labels.TryGetValue(step.GotoIf!.Label, out int target) && target > i)
                {
                    i = target - 1;
                }
                consecutiveFailures = 0;
                WriteCheckpoint(path, i + 1);
                continue;
            }
            if (step.Action == "call_agent")
            {
                string fireKey = $"{path}#{i}";
                if (step.Once && _agentFired.Contains(fireKey))
                {
                    consecutiveFailures = 0;
                    WriteCheckpoint(path, i + 1);
                    continue;
                }
                status = BuildAgentRequest(plan, steps, path, i, startAt, step);
                if (step.Once) { _agentFired.Add(fireKey); }
                consecutiveFailures = 0;
                if (status != PageStepStatus.Continue) { return true; }
                WriteCheckpoint(path, i + 1);
                continue;
            }
            status = RunStep(plan, step, hwnd, injector, out error);
            if (status == PageStepStatus.Failed)
            {
                string? page = null;
                if (plan.Pages.Count > 0 && McpTools.ObserveWindow(plan.Window, null) is { } stepObs)
                {
                    page = Recognize(plan, stepObs.Lines);
                }
                consecutiveFailures++;
                error = $"{path}[{i}] {step.Action}: {error} {FailureTag(page)}";
                if (step.Optional || !ShouldCircuitBreak(consecutiveFailures, plan.MaxConsecutiveFailures))
                {
                    status = PageStepStatus.Continue;
                    continue;
                }
                error += " circuit_break";
                WriteCriticPacket(plan, steps, path, i, startAt, error, 69,
                    $"步骤 {path}[{i}] {step.Action} 连续失败触发熔断,请诊断失败原因并只输出单步补丁",
                    page, null, null, null);
                return false;
            }
            consecutiveFailures = 0;
            WriteCheckpoint(path, i + 1);
            if (status != PageStepStatus.Continue) { return true; }
        }
        return true;
    }

    // 抓一帧带OCR,组装观察结果;抓帧失败也带回snapshot_error,不阻塞
    private (string? Page, List<AgentOcrLine> Lines, string? Snapshot, string? SnapshotError)
        CaptureScene(PageActionPlan plan, string? snapshotPath)
    {
        ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null, snapshotPath);
        List<AgentOcrLine> lines = [];
        string? page = null;
        if (obs is not null)
        {
            page = Recognize(plan, obs.Lines);
            foreach (OcrLine line in obs.Lines)
            {
                lines.Add(new AgentOcrLine(line.Text, line.Confidence,
                    line.Box.X, line.Box.Y, line.Box.Width, line.Box.Height));
            }
        }
        return (page, lines, obs?.Snapshot, obs?.SnapshotError);
    }

    private static List<string> PriorSteps(IReadOnlyList<PageActionStep> steps, int startAt, int index)
    {
        List<string> prior = [];
        for (int k = startAt; k < index && k < steps.Count; k++)
        {
            PageActionStep p = steps[k];
            prior.Add(string.IsNullOrWhiteSpace(p.Label) ? p.Action : $"{p.Action}#{p.Label}");
        }
        return prior;
    }

    // 步骤失败熔断前写信息隔离现场包给critic,失败不影响主流程
    private void WriteCriticPacket(
        PageActionPlan plan,
        IReadOnlyList<PageActionStep> steps,
        string path,
        int index,
        int startAt,
        string error,
        int exitCode,
        string instruction,
        string? page = null,
        List<AgentOcrLine>? lines = null,
        string? snapshot = null,
        string? snapshotError = null)
    {
        if (_checkpoint?.CriticPath is not { Length: > 0 } criticPath) { return; }
        page ??= Recognize(plan, McpTools.ObserveWindow(plan.Window, null)?.Lines ?? []);
        lines ??= CaptureScene(plan, null).Lines;
        new CriticRequest(
            1, "", exitCode, error, path, index, _checkpointIteration, page ?? "", lines,
            snapshot ?? "", snapshotError ?? "", PriorSteps(steps, startAt, index), instruction)
            .Save(criticPath);
    }

    // call_agent:抓一帧带OCR,组装现场包后挂起,抓帧失败也交付带snapshot_error的包,不阻塞
    private PageStepStatus BuildAgentRequest(
        PageActionPlan plan,
        IReadOnlyList<PageActionStep> steps,
        string path,
        int index,
        int startAt,
        PageActionStep step)
    {
        string snapshotPath = step.IncludeSnapshot
            ? Path.Combine("build", $"call-agent-{path.Replace('.', '-')}-{index}.bmp")
            : null!;
        (string? page, List<AgentOcrLine> lines, string? snapshot, string? snapshotError) =
            CaptureScene(plan, snapshotPath);
        _agentRequest = new AgentRequest(
            step.Reason ?? "", step.Prompt ?? "", path, index, page, lines,
            snapshot, snapshotError, PriorSteps(steps, startAt, index));
        WriteCriticPacket(plan, steps, path, index, startAt,
            step.Reason ?? "call_agent 挂起请求人工判定", 70, step.Prompt ?? "",
            page, lines, snapshot, snapshotError);
        return PageStepStatus.Stop;
    }

    internal static HsvBand? ToBand(PlanHsvBand? band) =>
        band is null ? null : new HsvBand(band.HMin, band.HMax, band.SMin, band.SMax, band.VMin, band.VMax);

    internal static IReadOnlyList<GroundBand> ToGroundBands(IReadOnlyList<PlanGroundBand>? bands)
    {
        if (bands is null || bands.Count == 0) { return []; }
        var result = new List<GroundBand>(bands.Count);
        foreach (PlanGroundBand g in bands)
        {
            if (string.IsNullOrWhiteSpace(g.Name) || g.Band is null) { continue; }
            result.Add(new GroundBand(g.Name,
                new HsvBand(g.Band.HMin, g.Band.HMax, g.Band.SMin, g.Band.SMax, g.Band.VMin, g.Band.VMax),
                g.Blocked));
        }
        return result;
    }

    // 小地图闭环走位:每拍只抓帧算朝向与目标方位，转够就前进，接近或停滞即结束
    private static bool WalkTo(
        PageActionPlan plan,
        PageActionStep step,
        IntPtr hwnd,
        IKeyInjector injector,
        out string error)
    {
        error = "";
        PlanSpatialOptions? spatial = plan.Spatial;
        int[]? roi = spatial?.Roi is { Length: 4 } r ? r : null;
        int[]? markerRoi = spatial?.MarkerRoi is { Length: 4 } mr ? mr : null;
        int[]? mts = spatial?.MarkerTemplateSize is { Length: 2 } s ? s : null;
        string? markerPath = spatial?.MarkerTemplate;
        byte[]? template = null;
        if (!string.IsNullOrWhiteSpace(markerPath) && File.Exists(markerPath))
        {
            template = File.ReadAllBytes(markerPath);
        }
        var options = new SpatialOptions(
            X0: roi?[0] ?? 30,
            Y0: roi?[1] ?? 30,
            X1: roi?[2] ?? 250,
            Y1: roi?[3] ?? 250,
            GainDegPerPx: step.NavGain != 0 ? step.NavGain : 0.10,
            TolDeg: step.NavTol > 0 ? step.NavTol : 12,
            MarkerX0: markerRoi?[0] ?? 150,
            MarkerY0: markerRoi?[1] ?? 350,
            MarkerX1: markerRoi?[2] ?? 1500,
            MarkerY1: markerRoi?[3] ?? 950)
        {
            ArrowBand = ToBand(spatial?.ArrowBand) ?? HsvBand.Cream,
            TargetBand = ToBand(spatial?.TargetBand) ?? HsvBand.Cyan,
            MarkerTemplate = template,
            MarkerTemplateW = mts?[0] ?? 34,
            MarkerTemplateH = mts?[1] ?? 34,
            MarkerMinScore = spatial?.MarkerMinScore > 0 ? spatial.MarkerMinScore : 0.6,
            GroundBands = ToGroundBands(spatial?.GroundBands),
            UseMarker = template is not null
        };
        int maxTicks = Math.Clamp(step.NavTicks > 0 ? step.NavTicks : 120, 1, 3000);
        int holdMs = Math.Clamp(step.NavHoldMs > 0 ? step.NavHoldMs : 800, 50, 5000);
        double arrivePx = step.NavArrivePx > 0 ? step.NavArrivePx : 6;
        int stallLimit = Math.Clamp(step.NavStallTicks > 0 ? step.NavStallTicks : 10, 2, 200);
        int turnSettleMs = Math.Clamp(step.NavTurnSettleMs, 0, 5000);
        int gapMs = Math.Clamp(step.NavGapMs, 0, 5000);
        string key = string.IsNullOrWhiteSpace(step.Key) ? "W" : step.Key;

        // 视角灵敏度随第一/第三人称变化，开走前转一格量出真实增益
        if (step.NavAutoGain)
        {
            int probeDx = Math.Clamp(step.NavProbeDx, 40, 2000);
            double? before = ReadHeading(plan.Window, options);
            if (before is { } h0 && McpTools.MouseMove(hwnd, probeDx, 0, injector, out error))
            {
                Thread.Sleep(turnSettleMs);
                double? after = ReadHeading(plan.Window, options);
                if (after is { } h1)
                {
                    double measured = WrapDeg(h1 - h0) / probeDx;
                    if (Math.Abs(measured) >= 0.02 && Math.Abs(measured) <= 1.0)
                    {
                        options = options with { GainDegPerPx = measured };
                    }
                }
            }
        }

        double bestAlong = double.MaxValue;
        int stall = 0;
        int turnStreak = 0;
        int deadTurns = 0;
        double? prevHeading = null;
        int prevDx = 0;
        var trace = new List<string>();
        for (int tick = 0; tick < maxTicks; tick++)
        {
            RoiFrame frame = McpTools.CaptureFrame(plan.Window);
            if (frame.Bgra.Length == 0)
            {
                error = "导航抓帧失败";
                return false;
            }

            SpatialReading? reading = options.UseMarker ? MinimapSpatial.MeasureMarker(frame, options) : null;
            bool markerMode = reading is not null;
            bool gridMode = false;
            if (reading is null && !options.UseMarker)
            {
                reading = MinimapSpatial.MeasureGrid(frame, options);
                gridMode = reading is not null;
            }
            // marker模式这一拍没看到标记（按V刷新时标记会闪一拍），跳过不动作，等下一拍
            if (reading is null && options.UseMarker)
            {
                Thread.Sleep(gapMs);
                continue;
            }
            if (reading is null)
            {
                reading = MinimapSpatial.Measure(frame, options);
            }
            if (reading is null)
            {
                error = "主画面标记/小地图箭头与目标标记均未识别";
                return false;
            }
            double rawHeading = reading.Heading;
            double gridX = reading.TargetX ?? 0, gridY = reading.TargetY ?? 0;
            int gx0 = markerMode ? 0 : options.X0, gy0 = markerMode ? 0 : options.Y0;
            int gx1 = markerMode ? frame.Width : options.X1, gy1 = markerMode ? frame.Height : options.Y1;
            double gdx = gridX - (gx0 + gx1) / 2.0;
            double gdy = gridY - (gy0 + gy1) / 2.0;
            double gridDist = Math.Sqrt(gdx * gdx + gdy * gdy);
            bool gridActive = markerMode || gridMode;
            string gridCell = gridActive
                ? MinimapSpatial.GridTurn(gridX, gridY, gx0, gy0, gx1, gy1)
                : "";

            // 转向后视角读数纹丝不动=输入被吞或箭头识别锁死，连续多拍直接报错别烧完maxTicks
            // marker模式按屏幕标记闭环，不读heading，此检测不适用
            if (!markerMode)
            {
                deadTurns = DeadTurnNext(deadTurns, prevDx, prevHeading, rawHeading);
                if (deadTurns >= DeadTurnLimit)
                {
                    error = $"转向无效: 连续{DeadTurnLimit}拍移动(dx={prevDx})视角无响应(h={rawHeading:0})，检查窗口焦点/UIPI/灵敏度 | {string.Join("; ", trace[^6..])}";
                    return false;
                }
            }

            // 上一拍转视角的实际响应比一次性标定可靠，逐拍校正增益的符号与大小
            if (!gridActive && step.NavAutoGain && prevDx != 0 && Math.Abs(prevDx) >= 30 && prevHeading is { } ph)
            {
                double observed = WrapDeg(rawHeading - ph) / prevDx;
                if (Math.Abs(observed) >= 0.02 && Math.Abs(observed) <= 1.0)
                {
                    options = options with { GainDegPerPx = observed };
                }
            }

            // 目标点就在正前方身边时才算到达，侧后方不算
            if (gridActive)
            {
                if (gridCell == "ahead" && gridDist <= arrivePx)
                {
                    error = "";
                    return true;
                }
            }
            else if (reading.Bearing is not null
                && reading.AlongPx >= 0
                && reading.AlongPx <= arrivePx
                && Math.Abs(reading.LateralPx ?? 0) <= arrivePx * 2)
            {
                error = "";
                return true;
            }

            string action;
            int dx = 0;
            if (gridActive)
            {
                if (gridCell == "ahead")
                {
                    action = "walk";
                }
                else
                {
                    double deg = gridCell == "uturn" ? 175 : 30;
                    dx = Math.Clamp(
                        MinimapSpatial.TurnDx(gridCell == "turn_left" ? -deg : deg, options.GainDegPerPx),
                        -1200, 1200);
                    action = gridCell;
                }
            }
            else
            {
                action = MinimapSpatial.Decide(reading, options);
                // 转了好几拍还对不齐就直接走，靠停滞检测兜底，避免原地打转
                if (action != "walk" && turnStreak >= 8) { action = "walk"; }
            }

            if (action == "walk")
            {
                turnStreak = 0;
                if (!McpTools.PressKey(hwnd, key, null, injector, 1, out error, holdMs)) { return false; }
            }
            else
            {
                if (!gridActive)
                {
                    double turnSource = action == "turn_to_open" ? reading.OpenDirDeg : reading.Err ?? 0;
                    dx = Math.Clamp(MinimapSpatial.TurnDx(turnSource, options.GainDegPerPx), -100, 100);
                }
                if (dx == 0)
                {
                    action = "walk";
                    turnStreak = 0;
                    if (!McpTools.PressKey(hwnd, key, null, injector, 1, out error, holdMs)) { return false; }
                }
                else
                {
                    turnStreak++;
                    // 转视角前按V刷新追踪标记，V重复按安全
                    if (!McpTools.PressKey(hwnd, "V", null, injector, 1, out error)) { return false; }
                    if (!McpTools.MouseMove(hwnd, dx, 0, injector, out error)) { return false; }
                    // 转视角后游戏需要时间渲染，抓早了拿到旧帧会反复误判
                    Thread.Sleep(turnSettleMs);
                    // 转完视角的固定操作:先短按W再点中键触发游戏导航，顺序不可换
                    if (!McpTools.PressKey(hwnd, key, null, injector, 1, out error, 100)) { return false; }
                    if (!McpTools.PressKey(hwnd, "MButton", null, injector, 1, out error)) { return false; }
                }
            }
            trace.Add($"t{tick}:{action} g={options.GainDegPerPx:0.000} h={reading.Heading:0} b={reading.Bearing?.ToString("0") ?? "-"} e={reading.Err?.ToString("0") ?? "-"} dx={dx} along={reading.AlongPx:0} lat={reading.LateralPx?.ToString("0") ?? "-"} grid={gridCell} bk={reading.BlockedBy} sc={reading.ClearancePx} tgt={reading.TargetX?.ToString("0") ?? "-"},{reading.TargetY?.ToString("0") ?? "-"}");
            if (reading.TargetX is { } tx && reading.TargetY is { } ty)
            {
                options = options with { PreferredTargetX = tx, PreferredTargetY = ty };
            }
            prevHeading = rawHeading;
            prevDx = dx;

            // 转向不改变along，只在实际前进的拍子上判停滞
            if (action == "walk" && gridActive)
            {
                if (gridDist < bestAlong - 2)
                {
                    bestAlong = gridDist;
                    stall = 0;
                }
                else
                {
                    stall++;
                }
            }
            else if (action == "walk" && reading.Bearing is not null)
            {
                if (reading.AlongPx < bestAlong - 2)
                {
                    bestAlong = reading.AlongPx;
                    stall = 0;
                }
                else
                {
                    stall++;
                }
            }

            if (stall >= stallLimit)
            {
                error = $"导航停滞: along_px={reading.AlongPx:0.0} blocked={reading.BlockedBy} | {string.Join("; ", trace)}";
                return false;
            }

            Thread.Sleep(gapMs);
        }

        error = $"导航超过{maxTicks}拍仍未接近目标 | {string.Join("; ", trace)}";
        return false;
    }

    // 只读朝向，用于增益标定与调试
    private static double? ReadHeading(string window, SpatialOptions options)
    {
        RoiFrame frame = McpTools.CaptureFrame(window);
        if (frame.Bgra.Length == 0) { return null; }
        return MinimapSpatial.Measure(frame, options)?.Heading;
    }

    private static double WrapDeg(double a)
    {
        double r = (a + 180) % 360;
        if (r < 0) { r += 360; }
        return r - 180;
    }

    // 转向后heading变化不足0.5°算无响应，连击到阈值前每拍由调用方累加
    internal const int DeadTurnLimit = 5;

    internal static int DeadTurnNext(int deadTurns, int prevDx, double? prevHeading, double rawHeading)
    {
        if (prevDx != 0 && Math.Abs(prevDx) >= 30 && prevHeading is { } ph
            && Math.Abs(WrapDeg(rawHeading - ph)) < 0.5)
        {
            return deadTurns + 1;
        }
        return 0;
    }

    internal static string FailureTag(string? page) => page is null ? "@no_page" : $"@page:{page}";

    internal static bool ShouldCircuitBreak(int consecutiveFailures, int threshold) =>
        threshold <= 0 || consecutiveFailures >= threshold;

    internal static bool ShouldGoto(GotoIfRule? rule, string? recognizedPage) =>
        rule is not null && recognizedPage is not null && recognizedPage == rule.Page;

    internal static bool StopIfHit(IReadOnlyList<OcrLine> lines, int w, int h, PageActionStep step)
    {
        if (step.Readout is not null)
        {
            IEnumerable<OcrLine> source = step.ReadoutRoi is { Length: 4 } roi
                ? lines.Where(l => l.Box.CenterX / w >= roi[0] && l.Box.CenterX / w <= roi[0] + roi[2]
                    && l.Box.CenterY / h >= roi[1] && l.Box.CenterY / h <= roi[1] + roi[3])
                : lines;
            double? value = source.Select(line => Readout.Parse(line.Text, step.Readout))
                .FirstOrDefault(x => x is not null);
            if (value is null) { return false; }
            if (step.ValueMin is { } min && value < min) { return false; }
            if (step.ValueMax is { } max && value > max) { return false; }
            return true;
        }

        IEnumerable<string> targets = step.Anchors.Count > 0
            ? step.Anchors
            : step.Anchor is not null ? [step.Anchor] : [];
        return targets.Any(target => lines.Any(line =>
            TextNormalizer.Fold(line.Text).Contains(TextNormalizer.Fold(target), StringComparison.Ordinal)));
    }

    internal static bool ClickIfHit(IReadOnlyList<OcrLine> lines, int w, int h, PageActionStep step)
    {
        bool hit = StopIfHit(lines, w, h, step);
        return step.Unless ? !hit : hit;
    }

    // 标签名之间可能互为前缀，命中多个时取最长的那个
    internal static string? MatchLabel(PageActionPlan plan, IReadOnlyList<OcrLine> lines)
    {
        string? best = null;
        foreach (string label in plan.LabelMap.Keys)
        {
            string folded = TextNormalizer.Fold(label);
            if (folded.Length == 0) { continue; }
            bool hit = lines.Any(line =>
                TextNormalizer.Fold(line.Text).Contains(folded, StringComparison.Ordinal));
            if (hit && (best is null || label.Length > best.Length)) { best = label; }
        }
        return best;
    }

    // 模板匹配点击:抓帧匹配到图标就点其中心，配了选项模板则优先匹配并按OptionKey选第一个
    private static bool ClickTemplate(
        PageActionPlan plan, PageActionStep step, IntPtr hwnd, IKeyInjector injector, out string error)
    {
        error = "";
        string? path = step.TemplatePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = $"模板文件不存在: {path}";
            return false;
        }
        byte[] template = File.ReadAllBytes(path);
        int[]? size = step.TemplateSize is { Length: 2 } t ? t : null;
        int tw = size?[0] ?? 20, th = size?[1] ?? 20;
        if (template.Length < tw * th) { error = "模板数据不足"; return false; }
        int[]? roi = step.TemplateRoi is { Length: 4 } r ? r : [0, 0, 1920, 1080];
        double minScore = step.TemplateMinScore > 0 ? step.TemplateMinScore : 0.7;

        byte[]? optTpl = null;
        int ow = 0, oh = 0;
        int[]? optRoi = null;
        double optScore = 0.7;
        if (!string.IsNullOrWhiteSpace(step.OptionTemplatePath) && File.Exists(step.OptionTemplatePath))
        {
            optTpl = File.ReadAllBytes(step.OptionTemplatePath);
            int[]? osz = step.OptionTemplateSize is { Length: 2 } s ? s : null;
            ow = osz?[0] ?? 20; oh = osz?[1] ?? 20;
            if (optTpl.Length >= ow * oh)
            {
                optRoi = step.OptionTemplateRoi is { Length: 4 } o ? o : [0, 0, 1920, 1080];
                optScore = step.OptionMinScore > 0 ? step.OptionMinScore : 0.7;
            }
            else { optTpl = null; }
        }
        string optKey = string.IsNullOrWhiteSpace(step.OptionKey) ? "F" : step.OptionKey;

        int maxClicks = step.Times > 0 ? step.Times : 30;
        int gap = Math.Clamp(step.IntervalMs > 0 ? step.IntervalMs : 300, 1, 10000);
        int missLimit = step.TemplateMissLimit > 0 ? step.TemplateMissLimit : 6;
        int missStreak = 0;

        for (int i = 0; i < maxClicks && missStreak < missLimit; i++)
        {
            RoiFrame frame = McpTools.CaptureFrame(plan.Window);
            if (frame.Bgra.Length == 0) { error = "抓帧失败"; return false; }
            if (optTpl is not null && optRoi is not null)
            {
                bool optHit = VisionNative.Match(frame.Bgra, frame.Width, frame.Height, frame.Stride,
                    optTpl, ow, oh, optRoi[0], optRoi[1], optRoi[2] - optRoi[0], optRoi[3] - optRoi[1], optScore,
                    out _, out _, out _);
                if (optHit)
                {
                    missStreak = 0;
                    if (!McpTools.PressKey(hwnd, optKey, null, injector, 1, out error)) { return false; }
                    Thread.Sleep(gap);
                    continue;
                }
            }
            bool hit = VisionNative.Match(frame.Bgra, frame.Width, frame.Height, frame.Stride,
                template, tw, th, roi[0], roi[1], roi[2] - roi[0], roi[3] - roi[1], minScore,
                out double cx, out double cy, out _);
            if (!hit)
            {
                missStreak++;
                Thread.Sleep(gap);
                continue;
            }
            missStreak = 0;
            double pctX = cx / frame.Width, pctY = cy / frame.Height;
            if (!McpTools.ClickAt(hwnd, pctX, pctY, new Win32FocusProbe(), injector, out _, out _, out error))
            {
                return false;
            }
            Thread.Sleep(gap);
        }
        return true;
    }

    // 持续转视角直到目标圈进入屏幕中间列，再执行plan指定的对准后按键
    private static bool TurnUntilCentered(
        PageActionPlan plan, PageActionStep step, IntPtr hwnd, IKeyInjector injector, out string error)
    {
        error = "";
        int denom = step.CenterBand > 1 ? step.CenterBand : 3;
        int dx = step.TurnDx != 0 ? step.TurnDx : 100;
        int maxTicks = step.TurnMaxTicks > 0 ? step.TurnMaxTicks : 40;
        int[] rv = step.TurnRoi is { Length: 4 } t ? t : step.TemplateRoi is { Length: 4 } r ? r : [60, 150, 1880, 760];
        int rx0 = rv[0], ry0 = rv[1], rx1 = rv[2], ry1 = rv[3];
        int interval = step.IntervalMs > 0 ? step.IntervalMs : 100;
        HsvBand band = ToBand(step.RingBand) ?? ToBand(plan.Spatial?.TargetBand) ?? HsvBand.Cyan;

        bool trace = Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1";
        int lastDir = -1;
        bool centered = false;
        double prevCx = -1;
        // 每拍按刷新键会把追踪标记弹回边缘,故只在转向开始前按一次
        if (!string.IsNullOrEmpty(step.RefreshKey) &&
            !PressTimes(hwnd, step.RefreshKey, injector, 1, 0, out error)) { return false; }
        Thread.Sleep(interval);
        for (int tick = 0; tick < maxTicks; tick++)
        {
            RoiFrame frame = McpTools.CaptureFrame(plan.Window);
            if (frame.Bgra.Length == 0) { error = "抓帧失败"; return false; }
            double third = frame.Width / (double)denom;
            double center = frame.Width / 2.0;
            var ring = MinimapSpatial.FindTargetRing(frame, band, rx0, ry0, rx1, ry1);
            bool hit = ring is not null;
            double cx = ring?.cx ?? 0, cy = ring?.cy ?? 0;
            if (trace)
            {
                string digest = FrameSignals.Analyze(frame).Digest;
                (ulong delivered, ulong tsMs) = McpTools.CaptureStats(plan.Window);
                var headingArrow = MinimapSpatial.FindArrow(frame, new SpatialOptions(
                    X0: 30, Y0: 30, X1: 280, Y1: 280));
                string hd = headingArrow is { } ha ? ha.heading.ToString("F0") : "?";
                Console.WriteLine($"TURN tick={tick} cx={cx:F0} cy={cy:F0} h={hd} d={digest} deliv={delivered} ts={tsMs}");
            }
            if (hit)
            {
                if (cx >= third && cx <= frame.Width - third)
                {
                    centered = true;
                    break;
                }
                // 转向步长大,圈一跳从一侧跨到另一侧,单帧采不到中间列;用相邻两拍跨越中心判定
                if (prevCx >= 0 && ((prevCx < center && cx > center) || (prevCx > center && cx < center)))
                {
                    if (trace) { Console.WriteLine($"TURN cross tick={tick} {prevCx:F0}->{cx:F0}"); }
                    centered = true;
                    break;
                }
                prevCx = cx;
                lastDir = cx < center ? -1 : 1;
            }
            if (!McpTools.MouseMove(hwnd, lastDir * Math.Abs(dx), 0, injector, out error)) { return false; }
            Thread.Sleep(interval);
        }

        if (!centered) { error = "转向超时未进中间列"; return false; }
        if (step.CenterKeys is { Length: > 0 } keys)
        {
            foreach (string key in keys)
            {
                if (!PressTimes(hwnd, key, injector, 1, 0, out error, step.CenterHoldMs)) { return false; }
            }
        }
        return true;
    }

    // 抓帧识别视野目标圈,把圈心换算成屏幕坐标后用触屏连续点击,触发游戏自动对齐
    private static bool TapTarget(
        PageActionPlan plan, PageActionStep step, IntPtr hwnd, IKeyInjector injector, out string error)
    {
        error = "";
        int[] rv = step.TurnRoi is { Length: 4 } t ? t : step.TemplateRoi is { Length: 4 } r ? r : [60, 150, 1880, 760];
        HsvBand band = ToBand(step.RingBand) ?? ToBand(plan.Spatial?.TargetBand) ?? HsvBand.Cyan;
        int times = step.TapTimes > 0 ? step.TapTimes : 2;
        int maxTicks = step.TurnMaxTicks > 0 ? step.TurnMaxTicks : 1;
        int interval = step.IntervalMs > 0 ? step.IntervalMs : 300;
        bool trace = Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1";

        for (int tick = 0; tick < maxTicks; tick++)
        {
            if (!string.IsNullOrEmpty(step.RefreshKey) &&
                !PressTimes(hwnd, step.RefreshKey, injector, 1, 0, out error)) { return false; }

            RoiFrame frame = McpTools.CaptureFrame(plan.Window);
            if (frame.Bgra.Length == 0) { error = "抓帧失败"; return false; }
            var ring = MinimapSpatial.FindTargetRing(frame, band, rv[0], rv[1], rv[2], rv[3]);
            if (ring is null) { error = "未识别到视野目标圈"; return false; }

            double pctX = (double)ring.Value.cx / frame.Width;
            double pctY = (double)ring.Value.cy / frame.Height;
            if (trace) { Console.WriteLine($"TAP tick={tick} cx={ring.Value.cx:F0} cy={ring.Value.cy:F0} pct={pctX:F3},{pctY:F3} times={times}"); }
            if (!new Win32FocusProbe().TryClientPoint(hwnd, pctX, pctY, out int sx, out int sy))
            {
                error = "目标圈pct转屏幕坐标失败";
                return false;
            }
            if (!McpTools.TouchTapScreen(hwnd, sx, sy, times, injector, out error)) { return false; }
            Thread.Sleep(interval);
        }
        return true;
    }

    // 读距离:裁剪数字区单独OCR,避开行首▼被整帧检测丢首位
    internal static double? ReadDistance(
        RoiFrame frame, IOcrSource ocr, IReadOnlyList<double>? roiPct, ReadoutDef def)
    {
        PixelRect r = roiPct is { Count: 4 }
            ? PixelRect.FromPct(roiPct, frame.Width, frame.Height)
            : PixelRect.Whole(frame.Width, frame.Height);
        if (r.IsEmpty) { return null; }
        IReadOnlyList<OcrLine> lines = ocr.Read(frame, new OcrReadSpec(null, r.X, r.Y, r.W, r.H));
        return lines.Select(l => Readout.Parse(l.Text, def)).FirstOrDefault(v => v is not null);
    }

    // 读多方向箭头模板:目录内arrow-<deg>.gray,角度取文件名
    private static IReadOnlyList<(byte[] Gray, double Deg)> LoadArrowTemplates(PlanSpatialOptions? spatial)
    {
        string? dir = spatial?.ArrowTemplatesDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) { return []; }
        var list = new List<(byte[] Gray, double Deg)>();
        foreach (string path in Directory.EnumerateFiles(dir, "arrow-*.gray"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string degPart = name["arrow-".Length..];
            if (!double.TryParse(degPart, out double deg)) { continue; }
            byte[] gray = File.ReadAllBytes(path);
            int side = (int)Math.Sqrt(gray.Length);
            if (side <= 0 || side * side != gray.Length) { continue; }
            list.Add((gray, deg));
        }
        list.Sort((a, b) => a.Deg.CompareTo(b.Deg));
        return list;
    }

    // 帧陈旧判定:只在主动操作后画面仍不变才累计,静止观测不误判
    internal static (int stale, bool rebuild) StaleFrameStep(
        int staleTicks, int limit, bool acted, bool digestChanged)
    {
        int next = acted && !digestChanged ? staleTicks + 1 : 0;
        return (next, next >= limit);
    }

    // 按距离分层导航:远走小地图黄线循线,近走视野青圈对准
    private static bool NavigateTo(
        PageActionPlan plan, PageActionStep step, IntPtr hwnd, IKeyInjector injector, out string error)
    {
        error = "";
        int maxTicks = step.TurnMaxTicks > 0 ? step.TurnMaxTicks : 40;
        double threshold = step.FarThresholdM > 0 ? step.FarThresholdM : 50;
        int dx = step.TurnDx != 0 ? step.TurnDx : 100;
        int recogTimeout = step.RecognitionTimeoutMs;
        bool probe = Environment.GetEnvironmentVariable("AGA_NAV_PROBE") == "1";
        bool fast = Environment.GetEnvironmentVariable("AGA_NAV_FAST") == "1";
        int settleMs = int.TryParse(Environment.GetEnvironmentVariable("AGA_NAV_SETTLE_MS"), out int sm) && sm > 0 ? sm : 250;
        if (int.TryParse(Environment.GetEnvironmentVariable("AGA_NAV_DX"), out int envDx) && envDx != 0)
        {
            dx = envDx;
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("AGA_NAV_TICKS"), out int envTicks) && envTicks > 0)
        {
            maxTicks = envTicks;
        }
        int denom = step.CenterBand > 1 ? step.CenterBand : 3;
        double deadzone = step.SteerDeadzoneDeg >= 0 ? step.SteerDeadzoneDeg : 25;
        HsvBand guideBand = ToBand(step.GuideBand) ?? HsvBand.Cream;
        HsvBand ringBand = ToBand(step.RingBand) ?? ToBand(plan.Spatial?.TargetBand) ?? HsvBand.Cyan;
        int[] groi = step.GuideRoi is { Length: 4 } g ? g : [0, 0, 298, 298];
        var arrowOpts = new SpatialOptions(
            X0: groi[0], Y0: groi[1], X1: groi[0] + groi[2], Y1: groi[1] + groi[3])
        {
            ArrowBand = ToBand(plan.Spatial?.ArrowBand) ?? HsvBand.Cream,
            ArrowTemplates = LoadArrowTemplates(plan.Spatial),
            ArrowTemplateMinScore = plan.Spatial?.ArrowTemplateMinScore is > 0 and < 1
                ? plan.Spatial.ArrowTemplateMinScore : 0.7
        };
        int[] nroi = step.TurnRoi is { Length: 4 } t
            ? t : step.TemplateRoi is { Length: 4 } r ? r : [60, 150, 1880, 760];
        ReadoutDef readout = step.Readout ?? new ReadoutDef { Pattern = @"\d+(?=m)" };
        var ocr = new SimdOcrSource();
        bool signal = Environment.GetEnvironmentVariable("AGA_NAV_SIGNAL") == "1";
        bool trace = Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1";
        bool noInput = Environment.GetEnvironmentVariable("AGA_PROBE_NOINPUT") == "1";
        double arrowX = (groi[0] + groi[2]) / 2.0, arrowY = (groi[1] + groi[3]) / 2.0;
        byte[]? prevSample = null;
        int staleLimit = int.TryParse(Environment.GetEnvironmentVariable("AGA_NAV_STALE_LIMIT"), out int sl) && sl > 0 ? sl : 3;
        string lastDigest = "";
        int staleTicks = 0;
        bool actedPrev = false;

        for (int tick = 0; tick < maxTicks; tick++)
        {
            RoiFrame frame = McpTools.CaptureFrame(plan.Window);
            // 帧陈旧检测:仅上一拍主动注入过操作(画面本应变)却digest不变才算冻结,静止时不误判
            if (frame.Bgra.Length > 0)
            {
                string digest = FrameSignals.Analyze(frame).Digest;
                bool rebuild;
                (staleTicks, rebuild) = StaleFrameStep(staleTicks, staleLimit, actedPrev, digest != lastDigest);
                lastDigest = digest;
                if (rebuild)
                {
                    if (trace) { Console.WriteLine($"NAV stale={staleTicks} rebuild session"); }
                    string beforeDigest = digest;
                    uint beforeGen = frame.Gen;
                    ulong beforeTs = frame.NativeTs;
                    McpTools.RecreateCaptureSession(plan.Window);
                    frame = McpTools.CaptureFrame(plan.Window);
                    if (trace) { Console.WriteLine($"NAVW rebuild before g={beforeGen} ts={beforeTs} d={beforeDigest} after g={frame.Gen} ts={frame.NativeTs} d={(frame.Bgra.Length > 0 ? FrameSignals.Analyze(frame).Digest : "")}"); }
                    lastDigest = "";
                    staleTicks = 0;
                }
            }
            actedPrev = false;
            if (frame.Bgra.Length == 0) { error = "抓帧失败"; return false; }
            double? meters = ReadDistance(frame, ocr, step.DistanceRoi, readout);
            string detail = "";
            if (trace) { Console.WriteLine($"NAV tick={tick} m={meters?.ToString("F0") ?? "?"}"); }
            if (!probe && meters is { } m && m <= 8)
            {
                if (!PressWalkCombo(hwnd, injector, step, out error)) { return false; }
                return true;
            }

            bool far = meters is null || meters.Value > threshold;
            var trueArrow = far ? MinimapSpatial.FindArrow(frame, arrowOpts) : null;
            if (far)
            {
                var anchor = MinimapSpatial.FindGuideAnchor(
                    frame, guideBand, groi[0], groi[1], groi[2], groi[3],
                    trueArrow?.ax ?? arrowX, trueArrow?.ay ?? arrowY);
                if (anchor.found)
                {
                    double err;
                    string arrowText = "none";
                    if (trueArrow is { } hitArrow)
                    {
                        err = MinimapSpatial.HeadingErrorDeg(anchor.cx, anchor.cy, hitArrow.ax, hitArrow.ay, hitArrow.heading);
                        arrowText = $"{hitArrow.ax},{hitArrow.ay} h={hitArrow.heading:F0}";
                    }
                    else
                    {
                        err = MinimapSpatial.SteerErrSignedDeg(anchor.cx, anchor.cy, arrowX, arrowY);
                    }
                    detail = $"guide a={anchor.cx:F0},{anchor.cy:F0} err={err:F0} arrow={arrowText}";
                    if (signal) { Console.WriteLine(MinimapSpatial.RouteSignal(err, deadzone)); }
                    if (trace) { Console.WriteLine($"NAV {detail}"); }
                    if (Math.Abs(err) > deadzone && !noInput)
                    {
                        // 转向前确保游戏在前台,失焦时UIPI会丢弃鼠标/按键注入
                        if (!EnsureForeground(hwnd, out error)) { return false; }
                        // 全程整步:细步低于转向死区会推不动,反而卡在死区外
                        int sd = err > 0 ? dx : -dx;
                        if (!McpTools.MouseMove(hwnd, sd, 0, injector, out error)) { return false; }
                        actedPrev = true;
                        // 转完按一下W让角色朝向跟着更新,否则箭头朝向不变、再识别还是老偏差
                        if (!probe && !PressTimes(hwnd, "W", injector, 1, 0, out error, step.CenterHoldMs)) { return false; }
                        // 等画面转完稳定,否则抓帧撞上运动模糊读到乱朝向
                        if (settleMs > 0) { Thread.Sleep(settleMs); }
                    }
                }
                else if (signal) { Console.WriteLine("N"); }
                else if (trace) { Console.WriteLine("NAV guide none"); }
            }
            else
            {
                var ring = MinimapSpatial.FindTargetRing(frame, ringBand, nroi[0], nroi[1], nroi[2], nroi[3]);
                if (ring is not null)
                {
                    double third = frame.Width / (double)denom;
                    double center = frame.Width / 2.0;
                    double cx = ring.Value.cx;
                    detail = $"ring cx={cx:F0} third={third:F0}";
                    if (signal) { Console.WriteLine(MinimapSpatial.RouteSignalByCx(cx, frame.Width, third)); }
                    if (trace) { Console.WriteLine($"NAV {detail}"); }
                    if ((cx < third || cx > frame.Width - third) && !noInput)
                    {
                        if (!EnsureForeground(hwnd, out error)) { return false; }
                        int sd = cx < center ? -dx : dx;
                        if (!McpTools.MouseMove(hwnd, sd, 0, injector, out error)) { return false; }
                        actedPrev = true;
                    }
                }
                else if (signal) { Console.WriteLine("N"); }
                else if (trace) { Console.WriteLine("NAV ring none"); }
            }

            if (probe)
            {
                var probeRing = MinimapSpatial.FindTargetRing(frame, ringBand, nroi[0], nroi[1], nroi[2], nroi[3]);
                string ringText = probeRing is { } pr ? pr.cx.ToString("F0") : "none";
                bool isFg = new Win32FocusProbe().IsForeground(hwnd);
                byte[] sample = new byte[256];
                int stride = Math.Max(1, frame.Bgra.Length / sample.Length);
                for (int k = 0; k < sample.Length; k++) { sample[k] = frame.Bgra.Span[k * stride]; }
                int diff = 0;
                if (prevSample is not null)
                {
                    for (int k = 0; k < sample.Length; k++)
                    {
                        if (Math.Abs(sample[k] - prevSample[k]) > 8) { diff++; }
                    }
                }
                prevSample = sample;
                string frameDigest = FrameSignals.Analyze(frame).Digest;
                (ulong delivered, ulong tsMs) = McpTools.CaptureStats(plan.Window);
                if (trace) { Console.WriteLine($"PROBE tick={tick} m={meters?.ToString("F0") ?? "?"} dx={dx} ringCx={ringText} fg={isFg} diff={diff} d={frameDigest} deliv={delivered} ts={tsMs} {detail}"); }
                if (Environment.GetEnvironmentVariable("AGA_PROBE_NOINPUT") == "1")
                {
                    Thread.Sleep(120);
                    continue;
                }
                if (!EnsureForeground(hwnd, out error)) { return false; }
                if (Environment.GetEnvironmentVariable("AGA_PROBE_WALK") == "1")
                {
                    if (!PressTimes(hwnd, "W", injector, 3, 60, out error, 180)) { return false; }
                }
                else if (tick == 0 && !PressTimes(hwnd, "W", injector, 1, 0, out error, 20)) { return false; }
                if (!McpTools.MouseMove(hwnd, dx, 0, injector, out error)) { return false; }
                actedPrev = true;
                Thread.Sleep(120);
                continue;
            }

            // signal或快速模式跳过对准等待,让转+W再识别快速迭代
            if (signal || fast) { continue; }

            // 转向后重抓帧,远分支等箭头偏差进死区,近分支等目标圈进中间列,对准了才走
            long recogDeadline = recogTimeout > 0 ? Environment.TickCount64 + recogTimeout : long.MaxValue;
            bool aligned = false;
            string alignFrameDigest = trace && frame.Bgra.Length > 0 ? FrameSignals.Analyze(frame).Digest : "";
            while (Environment.TickCount64 < recogDeadline)
            {
                RoiFrame next = McpTools.CaptureFrame(plan.Window);
                // 新帧判据:native帧时间戳推进或会话重建,不用读取重试序号Tick
                bool fresh = next.NativeTs != frame.NativeTs || next.Gen != frame.Gen;
                if (trace)
                {
                    string nextDigest = next.Bgra.Length > 0 ? FrameSignals.Analyze(next).Digest : "";
                    Console.WriteLine($"NAVW fT={frame.Tick} fTs={frame.NativeTs} fG={frame.Gen} fD={alignFrameDigest} nT={next.Tick} nTs={next.NativeTs} nG={next.Gen} nD={nextDigest} fresh={fresh}");
                }
                if (next.Bgra.Length > 0 && fresh)
                {
                    if (far)
                    {
                        var alignArrow = MinimapSpatial.FindArrow(next, arrowOpts);
                        var anchor = MinimapSpatial.FindGuideAnchor(next, guideBand, groi[0], groi[1], groi[2], groi[3],
                            alignArrow?.ax ?? arrowX, alignArrow?.ay ?? arrowY);
                        if (anchor.found)
                        {
                            double err;
                            string at = "arrow=none";
                            if (alignArrow is { } hitA)
                            {
                                err = MinimapSpatial.HeadingErrorDeg(anchor.cx, anchor.cy, hitA.ax, hitA.ay, hitA.heading);
                                at = $"arrow={hitA.ax},{hitA.ay} h={hitA.heading:F0}";
                            }
                            else
                            {
                                err = MinimapSpatial.SteerErrSignedDeg(anchor.cx, anchor.cy, arrowX, arrowY);
                            }
                            aligned = Math.Abs(err) <= deadzone;
                            if (trace) { Console.WriteLine($"NAV align err={err:F0} dead={deadzone:F0} {at}"); }
                        }
                    }
                    else
                    {
                        var ring = MinimapSpatial.FindTargetRing(next, ringBand, nroi[0], nroi[1], nroi[2], nroi[3]);
                        if (ring is { } ringHit)
                        {
                            double third = next.Width / (double)denom;
                            aligned = ringHit.cx >= third && ringHit.cx <= next.Width - third;
                            if (trace) { Console.WriteLine($"NAV align cx={ringHit.cx:F0} third={third:F0}"); }
                        }
                    }
                    if (aligned)
                    {
                        frame = next;
                        break;
                    }
                }
                Thread.Sleep(30);
            }
            if (trace) { Console.WriteLine($"NAV recog={(aligned ? "ok" : "timeout")}"); }
            if (!aligned) { continue; }

            if (!PressWalkCombo(hwnd, injector, step, out error)) { return false; }
        }
        if (probe) { return true; }
        error = "导航超时未到达";
        return false;
    }

    // 走位拍:对准后按center_keys顺序出招(W点按+MButton),没配则退回walk_key
    private static bool PressWalkCombo(
        IntPtr hwnd, IKeyInjector injector, PageActionStep step, out string error)
    {
        error = "";
        if (step.CenterKeys is { Length: > 0 } keys)
        {
            foreach (string key in keys)
            {
                if (!PressTimes(hwnd, key, injector, 1, 0, out error, step.CenterHoldMs)) { return false; }
            }
            return true;
        }
        string walkKey = string.IsNullOrEmpty(step.WalkKey) ? "W" : step.WalkKey;
        int hold = step.WalkHoldMs > 0 ? step.WalkHoldMs : 1200;
        return PressTimes(hwnd, walkKey, injector, 1, 0, out error, hold);
    }

    private static bool PressTimes(
        IntPtr hwnd,
        string key,
        IKeyInjector injector,
        int times,
        int gapMs,
        out string error,
        int holdMs = 0)
    {
        error = "";
        int hold = holdMs > 0 ? holdMs : 20;
        for (int i = 0; i < times; i++)
        {
            if (!McpTools.PressKey(hwnd, key, null, injector, 1, out error, hold)) { return false; }
            if (i + 1 < times) { Thread.Sleep(Math.Clamp(gapMs, 0, 10000)); }
        }
        return true;
    }

    private PageStepStatus RunStep(
        PageActionPlan plan,
        PageActionStep step,
        IntPtr hwnd,
        IKeyInjector injector,
        out string error)
    {
        error = "";
        ObserveOutcome? obs = null;
        if (plan.GlobalClicks.Count > 0 || plan.GlobalKeys.Count > 0)
        {
            obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
            if (ApplyGlobals(plan, hwnd, injector, obs)) { obs = McpTools.ObserveWindow(plan.Window, null); }
        }
        if (step.SkipIfPage is not null || step.SkipIfPages.Count > 0)
        {
            obs ??= McpTools.ObserveWindow(plan.Window, null);
            if (obs is not null)
            {
                string? page = Recognize(plan, obs.Lines);
                if (page is not null && (page == step.SkipIfPage || step.SkipIfPages.Contains(page))) { return PageStepStatus.Continue; }
            }
        }
        if (step.Action is "click" or "click_any" or "click_at" or "click_if" or "close" or "press" or "next" or "back" or "drag" or "mouse_move" or "click_label" or "click_template" or "turn_until_centered" or "navigate_to"
            && !EnsureForeground(hwnd, out error))
        {
            return PageStepStatus.Failed;
        }
        if (step.Action == "stop_if")
        {
            obs ??= McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
            return StopIfHit(obs.Lines, obs.W, obs.H, step) ? PageStepStatus.Stop : PageStepStatus.Continue;
        }
        if (step.Action == "skip_iteration_if")
        {
            obs ??= McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
            if (!StopIfHit(obs.Lines, obs.W, obs.H, step)) { return PageStepStatus.Continue; }
            return ReturnToPage(plan, step.ReturnPage!, hwnd, injector, step.BackPct, out error)
                ? PageStepStatus.SkipIteration
                : PageStepStatus.Failed;
        }
        if (step.Action == "wait")
        {
            SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
            int timeout = step.TimeoutMs > 0 ? step.TimeoutMs : 6000;
            if ((!string.IsNullOrWhiteSpace(step.Anchor) || step.Anchors.Count > 0)
                && !WaitForAnchor(plan, hwnd, injector, step, timeout, out error))
            {
                return PageStepStatus.Failed;
            }
            if (step.Expect is not null && !WaitForPage(plan, hwnd, injector, step.Expect, out error, timeout))
            {
                return PageStepStatus.Failed;
            }
            if (step.ExpectAny.Count > 0 && !WaitForAnyPage(plan, hwnd, injector, step.ExpectAny, out error, timeout))
            {
                return PageStepStatus.Failed;
            }
            return PageStepStatus.Continue;
        }
        if (step.Action == "press" || step.Action == "next")
        {
            int times = step.DoublePress ? 2 : Math.Max(1, step.Times);
            if (step.IntervalMs > 0)
            {
                long deadline = Environment.TickCount64 + Math.Clamp(step.TimeoutMs > 0 ? step.TimeoutMs : 60000, 0, 600000);
                bool reached = false;
                bool pressed = false;
                while (Environment.TickCount64 < deadline)
                {
                    ObserveOutcome? current = McpTools.ObserveWindow(plan.Window, null);
                    if (current is not null)
                    {
                        if (ApplyGlobals(plan, hwnd, injector, current)) { current = McpTools.ObserveWindow(plan.Window, null); }
                        if (ShouldAcceptPressPage(pressed, plan, current?.Lines, step.Expect, step.ExpectAny)) { reached = true; break; }
                    }
                    if (!PressTimes(hwnd, step.Key!, injector, times, step.PressGapMs, out error, step.HoldMs)) { return PageStepStatus.Failed; }
                    pressed = true;
                    Thread.Sleep(Math.Clamp(step.IntervalMs, 1, 10000));
                }
                if (!reached)
                {
                    ObserveOutcome? current = McpTools.ObserveWindow(plan.Window, null);
                    reached = current is not null && (MatchesExpect(plan, current.Lines, step.Expect, step.ExpectAny)
                        || MatchesExpect(plan, current.Lines, null, step.TimeoutExpectAny));
                }
                if (!reached)
                {
                    error = step.ExpectAny.Count > 0
                        ? $"未进入页面: {string.Join("|", step.ExpectAny)}"
                        : $"未进入页面: {step.Expect}";
                    return PageStepStatus.Failed;
                }
                SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
                return PageStepStatus.Continue;
            }
            if (!PressTimes(hwnd, step.Key!, injector, times, step.PressGapMs, out error, step.HoldMs)) { return PageStepStatus.Failed; }
        }
        else if (step.Action == "click_at")
        {
            if (step.IntervalMs > 0)
            {
                long deadline = Environment.TickCount64 + Math.Clamp(step.TimeoutMs > 0 ? step.TimeoutMs : 60000, 0, 600000);
                bool reached = false;
                while (Environment.TickCount64 < deadline)
                {
                    ObserveOutcome? current = McpTools.ObserveWindow(plan.Window, null);
                    if (current is not null)
                    {
                        if (ApplyGlobals(plan, hwnd, injector, current)) { current = McpTools.ObserveWindow(plan.Window, null); }
                        if (ShouldAcceptClickAtPage(plan, current?.Lines, step.Expect, step.ExpectAny)) { reached = true; break; }
                    }
                    if (!ClickRepeat(hwnd, step.AtPct![0], step.AtPct[1], EffectiveTimes(step), step.PressGapMs, injector, out error))
                    {
                        return PageStepStatus.Failed;
                    }
                    Thread.Sleep(Math.Clamp(step.IntervalMs, 1, 10000));
                }
                if (!reached)
                {
                    ObserveOutcome? current = McpTools.ObserveWindow(plan.Window, null);
                    reached = current is not null && (MatchesExpect(plan, current.Lines, step.Expect, step.ExpectAny)
                        || MatchesExpect(plan, current.Lines, null, step.TimeoutExpectAny));
                }
                if (!reached)
                {
                    error = step.ExpectAny.Count > 0
                        ? $"未进入页面: {string.Join("|", step.ExpectAny)}"
                        : $"未进入页面: {step.Expect}";
                    return PageStepStatus.Failed;
                }
                SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
                return PageStepStatus.Continue;
            }
            if (!ClickRepeat(hwnd, step.AtPct![0], step.AtPct[1], EffectiveTimes(step), step.PressGapMs, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "drag")
        {
            int ms = Math.Clamp(step.DragMs > 0 ? step.DragMs : 500, 1, 10000);
            if (!McpTools.DragAt(hwnd, step.FromPct![0], step.FromPct[1],
                    step.ToPct![0], step.ToPct[1], ms,
                    new Win32FocusProbe(), injector, out _, out _, out _, out _, out error))
            {
                return PageStepStatus.Failed;
            }
            SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
            if (step.Expect is not null
                && !WaitForPage(plan, hwnd, injector, step.Expect, out error,
                    step.TimeoutMs > 0 ? step.TimeoutMs : 6000))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "walk_to")
        {
            if (!WalkTo(plan, step, hwnd, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "click_template")
        {
            if (!ClickTemplate(plan, step, hwnd, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "turn_until_centered")
        {
            if (!TurnUntilCentered(plan, step, hwnd, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "tap_target")
        {
            if (!TapTarget(plan, step, hwnd, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "navigate_to")
        {
            if (!NavigateTo(plan, step, hwnd, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "mouse_move")
        {
            if (!McpTools.MouseMove(hwnd, step.Dx, step.Dy, injector, out error))
            {
                return PageStepStatus.Failed;
            }
            SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
        }
        else if (step.Action == "capture_label")
        {
            int timeout = step.TimeoutMs > 0 ? step.TimeoutMs : 0;
            int gap = step.IntervalMs > 0 ? Math.Clamp(step.IntervalMs, 1, 10000) : 600;
            long deadline = Environment.TickCount64 + timeout;
            string? label = null;
            while (true)
            {
                obs = McpTools.ObserveWindow(plan.Window, null);
                if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
                label = MatchLabel(plan, obs.Lines);
                if (label is not null) { break; }
                if (timeout <= 0 || Environment.TickCount64 >= deadline) { break; }
                SleepWithGlobals(plan, hwnd, injector, gap);
            }
            if (label is null)
            {
                if (step.Optional) { return PageStepStatus.Continue; }
                error = $"未识别到标签: {string.Join(",", plan.LabelMap.Keys)}";
                return PageStepStatus.Failed;
            }
            _label = label;
            SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
            return PageStepStatus.Continue;
        }
        else if (step.Action == "click_label")
        {
            double[]? pct = null;
            if (_label is not null && plan.LabelMap.TryGetValue(_label, out double[]? mapped) && mapped is { Length: 2 })
            {
                pct = mapped;
            }
            pct ??= step.AtPct;
            if (pct is not { Length: 2 })
            {
                if (step.Optional) { return PageStepStatus.Continue; }
                error = _label is null ? "click_label 没有识别到标签且未配置 at_pct 兜底" : $"label_map 缺少标签坐标: {_label}";
                return PageStepStatus.Failed;
            }
            if (!ClickRepeat(hwnd, pct[0], pct[1], EffectiveTimes(step), step.PressGapMs, injector, out error))
            {
                return PageStepStatus.Failed;
            }
            SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
            return PageStepStatus.Continue;
        }
        else if (step.Action == "click_if")
        {
            obs ??= McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
            if (!ClickIfHit(obs.Lines, obs.W, obs.H, step)) { return PageStepStatus.Continue; }
            if (!ClickRepeat(hwnd, step.AtPct![0], step.AtPct[1], EffectiveTimes(step), step.PressGapMs, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "close")
        {
            double[] pct = step.AtPct ?? plan.ClosePct;
            if (pct.Length != 2
                || !ClickRepeat(hwnd, pct[0], pct[1], EffectiveTimes(step), step.PressGapMs, injector, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "back")
        {
            if (!TryClick(plan.Window, "返回", "unique", out _))
            {
                double[] pct = step.BackPct ?? [0.91, 0.96];
                if (pct.Length != 2
                    || !McpTools.ClickAt(hwnd, pct[0], pct[1], new Win32FocusProbe(), injector, out _, out _, out error))
                {
                    return PageStepStatus.Failed;
                }
            }
        }
        else
        {
            if (step.Action == "click")
            {
                if (!TryClickPct(plan.Window, step.Anchor!, step.Selection, out double cx, out double cy, out error)
                    || !ClickRepeat(hwnd, cx, cy, EffectiveTimes(step), step.PressGapMs, injector, out error))
                {
                    return PageStepStatus.Failed;
                }
            }
            else
            {
                bool clicked = false;
                foreach (string anchor in step.Anchors)
                {
                    if (TryClickPct(plan.Window, anchor, step.Selection, out double cx, out double cy, out error)
                        && ClickRepeat(hwnd, cx, cy, EffectiveTimes(step), step.PressGapMs, injector, out error))
                    {
                        clicked = true;
                        break;
                    }
                }
                if (!clicked)
                {
                    if (step.Optional) { return PageStepStatus.Continue; }
                    error = $"未命中锚点: {string.Join(",", step.Anchors)}";
                    return PageStepStatus.Failed;
                }
            }
        }

        if (step.Expect is not null
            && !WaitForPage(plan, hwnd, injector, step.Expect, out error, step.TimeoutMs > 0 ? step.TimeoutMs : 6000))
        {
            return PageStepStatus.Failed;
        }
        if (step.ExpectAny.Count > 0
            && !WaitForAnyPage(plan, hwnd, injector, step.ExpectAny, out error, step.TimeoutMs > 0 ? step.TimeoutMs : 6000))
        {
            return PageStepStatus.Failed;
        }
        SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
        return PageStepStatus.Continue;
    }

    internal static bool EnsureForeground(IntPtr hwnd, out string error)
        => EnsureForeground(hwnd, new Win32FocusProbe(), out error);

    internal static bool EnsureForeground(IntPtr hwnd, IFocusProbe probe, out string error)
    {
        error = "";
        if (!probe.IsForeground(hwnd) && !WindowFinder.TryActivate(hwnd))
        {
            error = "窗口切不到前台，已取消输入";
            return false;
        }
        if (!probe.IsForeground(hwnd))
        {
            error = "窗口不在前台，已取消输入";
            return false;
        }
        return true;
    }

    private bool ReturnToPage(
        PageActionPlan plan,
        string pageId,
        IntPtr hwnd,
        IKeyInjector injector,
        double[]? backPct,
        out string error)
    {
        error = "";
        if (IsPage(plan, pageId)) { return true; }
        if (!EnsureForeground(hwnd, out error)) { return false; }
        if (!TryClick(plan.Window, "返回", "unique", out _))
        {
            double[] pct = backPct ?? [0.91, 0.96];
            if (pct.Length != 2
                || !McpTools.ClickAt(hwnd, pct[0], pct[1], new Win32FocusProbe(), injector, out _, out _, out error))
            {
                return false;
            }
        }
        return WaitForPage(plan, hwnd, injector, pageId, out error);
    }

    private static bool TryClick(
        string window,
        string anchor,
        string selection,
        out string error)
    {
        return TryClickPct(window, anchor, selection, out double _, out double _, out error);
    }

    // 定位锚点但不点击，供双击等需要同一坐标连续点击的场景复用
    private static bool TryClickPct(
        string window,
        string anchor,
        string selection,
        out double cx,
        out double cy,
        out string error)
    {
        cx = 0;
        cy = 0;
        error = "";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) { Thread.Sleep(300); }
            ObserveOutcome? obs = McpTools.ObserveWindow(window, null);
            if (obs is null) { error = "捕获失败"; continue; }
            if (McpTools.AnchorPct(obs.Lines, anchor, obs.W, obs.H) is { } pct)
            {
                cx = pct.Cx;
                cy = pct.Cy;
                return true;
            }
            string target = TextNormalizer.Fold(anchor);
            List<OcrLine> hits = [.. obs.Lines.Where(x => TextNormalizer.Fold(x.Text).Contains(target, StringComparison.Ordinal))];
            if (selection == "center")
            {
                hits = [.. hits.Where(x => x.Box.CenterX / obs.W is >= 0.42 and <= 0.58)];
            }
            OcrLine? hit = selection == "first" ? hits.FirstOrDefault() : hits.Count == 1 ? hits[0] : null;
            if (hit is not null)
            {
                cx = hit.Value.Box.CenterX / obs.W;
                cy = hit.Value.Box.CenterY / obs.H;
                return true;
            }
            error = $"未找到锚点: {anchor}";
        }
        return false;
    }

    // 同一坐标连点times次，间隔钳制在1s内保证双击语义
    private static bool ClickRepeat(
        IntPtr hwnd,
        double cx,
        double cy,
        int times,
        int gapMs,
        IKeyInjector injector,
        out string error)
    {
        error = "";
        for (int i = 0; i < times; i++)
        {
            if (!McpTools.ClickAt(hwnd, cx, cy, new Win32FocusProbe(), injector, out _, out _, out error))
            {
                return false;
            }
            if (i + 1 < times) { Thread.Sleep(Math.Clamp(gapMs, 0, 1000)); }
        }
        return true;
    }

    private static int EffectiveTimes(PageActionStep step) => step.DoublePress ? 2 : Math.Max(1, step.Times);

    private static bool IsPage(PageActionPlan plan, string? pageId)
    {
        if (pageId is null) { return false; }
        ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
        return obs is not null && Recognize(plan, obs.Lines) == pageId;
    }

    private bool WaitForAnchor(
        PageActionPlan plan,
        IntPtr hwnd,
        IKeyInjector injector,
        PageActionStep step,
        int timeoutMs,
        out string error)
    {
        error = "";
        long deadline = Environment.TickCount64 + Math.Clamp(timeoutMs, 0, 600000);
        do
        {
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is not null)
            {
                if (ApplyGlobals(plan, hwnd, injector, obs)) { obs = McpTools.ObserveWindow(plan.Window, null); }
                if (obs is not null)
                {
                    bool hit = StopIfHit(obs.Lines, obs.W, obs.H, step);
                    if (step.UntilGone ? !hit : hit) { return true; }
                }
            }
            Thread.Sleep(300);
        }
        while (Environment.TickCount64 < deadline);
        string label = step.Anchors.Count > 0 ? string.Join("|", step.Anchors) : step.Anchor ?? "";
        error = step.UntilGone ? $"锚点未消失: {label}" : $"锚点未出现: {label}";
        return false;
    }

    private bool WaitForPage(
        PageActionPlan plan,
        IntPtr hwnd,
        IKeyInjector injector,
        string pageId,
        out string error,
        int timeoutMs = 6000)
    {
        error = "";
        long deadline = Environment.TickCount64 + Math.Clamp(timeoutMs, 0, 600000);
        do
        {
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is not null)
            {
                if (ApplyGlobals(plan, hwnd, injector, obs)) { obs = McpTools.ObserveWindow(plan.Window, null); }
                if (obs is not null && Recognize(plan, obs.Lines) == pageId) { return true; }
            }
            Thread.Sleep(300);
        }
        while (Environment.TickCount64 < deadline);
        error = $"未进入页面: {pageId}";
        return false;
    }

    private bool WaitForAnyPage(
        PageActionPlan plan,
        IntPtr hwnd,
        IKeyInjector injector,
        IReadOnlyList<string> pageIds,
        out string error,
        int timeoutMs = 6000)
    {
        error = "";
        long deadline = Environment.TickCount64 + Math.Clamp(timeoutMs, 0, 600000);
        do
        {
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is not null)
            {
                if (ApplyGlobals(plan, hwnd, injector, obs)) { obs = McpTools.ObserveWindow(plan.Window, null); }
                if (obs is not null && MatchesExpect(plan, obs.Lines, null, pageIds)) { return true; }
            }
            Thread.Sleep(300);
        }
        while (Environment.TickCount64 < deadline);
        error = $"未进入页面: {string.Join("|", pageIds)}";
        return false;
    }

    internal static string? Recognize(PageActionPlan plan, IReadOnlyList<OcrLine> lines)
    {
        string? best = null;
        int bestScore = 0;
        foreach ((string id, PageActionPage page) in plan.Pages)
        {
            int score = page.Anchors.Count(anchor => lines.Any(line =>
                TextNormalizer.Fold(line.Text).Contains(TextNormalizer.Fold(anchor), StringComparison.Ordinal)));
            if (score <= bestScore) { continue; }
            bestScore = score;
            best = id;
        }
        return best;
    }

    internal static bool ShouldAcceptPressPage(
        bool pressed,
        PageActionPlan plan,
        IReadOnlyList<OcrLine>? lines,
        string? expect,
        IReadOnlyList<string> expectAny)
        => pressed && lines is not null && MatchesExpect(plan, lines, expect, expectAny);

    internal static bool ShouldAcceptClickAtPage(
        PageActionPlan plan,
        IReadOnlyList<OcrLine>? lines,
        string? expect,
        IReadOnlyList<string> expectAny)
        => lines is not null && MatchesExpect(plan, lines, expect, expectAny);

    internal static bool MatchesExpect(
        PageActionPlan plan,
        IReadOnlyList<OcrLine> lines,
        string? expect,
        IReadOnlyList<string> expectAny)
    {
        string? page = Recognize(plan, lines);
        return page is not null && (page == expect || expectAny.Contains(page));
    }

    // 指纹按量化格+文本排序拼条目，照搬IR的ElementBox方案，1px抖动不换指纹，同名条目异位可区分
    internal static string Fingerprint(
        PageActionPlan plan,
        string pageId,
        IReadOnlyList<OcrLine> lines,
        int width,
        int height)
    {
        PageActionPage page = plan.Pages[pageId];
        IEnumerable<OcrLine> source = lines;
        if (page.IdentityPct is { Length: 4 } pct)
        {
            double x = pct[0], y = pct[1], w = pct[2], h = pct[3];
            IEnumerable<OcrLine> selected = lines.Where(line =>
                line.Box.CenterX / width >= x && line.Box.CenterX / width <= x + w
                && line.Box.CenterY / height >= y && line.Box.CenterY / height <= y + h);
            if (selected.Any()) { source = selected; }
        }

        if (width <= 0 || height <= 0) { return ""; }
        var entries = source
            .Where(l => !string.IsNullOrWhiteSpace(l.Text))
            .Select(l => $"{ElementBox.Quantize(l.Box.CenterY / height)},{ElementBox.Quantize(l.Box.CenterX / width)}:{TextNormalizer.Fold(l.Text)}")
            .Distinct()
            .OrderBy(v => v, StringComparer.Ordinal);
        return string.Join("|", entries);
    }

    internal static bool WaitForFingerprintChange(
        PageActionPlan plan,
        string pageId,
        string previous,
        Func<ObserveOutcome?> observe,
        Action? onPoll,
        out string error,
        int timeoutMs = 5000)
    {
        error = "";
        long deadline = Environment.TickCount64 + Math.Clamp(timeoutMs, 0, 600000);
        do
        {
            onPoll?.Invoke();
            ObserveOutcome? obs = observe();
            if (obs is not null && Recognize(plan, obs.Lines) == pageId
                && Fingerprint(plan, pageId, obs.Lines, obs.W, obs.H) != previous)
            {
                return true;
            }
            long remaining = deadline - Environment.TickCount64;
            if (remaining > 0) { Thread.Sleep((int)Math.Min(300, remaining)); }
        }
        while (Environment.TickCount64 < deadline);
        error = "advance 后页面指纹未变化，条目可能没有切换";
        return false;
    }

    private bool ReturnToStart(
        PageActionPlan plan,
        IntPtr hwnd,
        IKeyInjector injector,
        string first,
        out string error)
    {
        error = "";
        if (plan.Loop is null || first.Length == 0) { return true; }
        for (int i = 0; i < 100; i++)
        {
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is not null)
            {
                if (ApplyGlobals(plan, hwnd, injector, obs)) { obs = McpTools.ObserveWindow(plan.Window, null); }
                if (obs is not null && Fingerprint(plan, plan.Loop.Page, obs.Lines, obs.W, obs.H) == first) { return true; }
            }
            if (!EnsureForeground(hwnd, out error)) { return false; }
            if (!McpTools.PressKey(hwnd, plan.Loop.BackKey, null, injector, 1, out error)) { return false; }
            Thread.Sleep(150);
        }
        error = "无法回到起始项";
        return false;
    }

    private bool ApplyGlobals(PageActionPlan plan, IntPtr hwnd, IKeyInjector injector, ObserveOutcome? obs)
    {
        if ((_globals is null || plan.GlobalClicks.Count == 0)
            && (_globalPixels is null || plan.GlobalPixels.Count == 0)
            && (_globalKeys is null || plan.GlobalKeys.Count == 0)) { return false; }
        obs ??= McpTools.ObserveWindow(plan.Window, null);
        if (obs is null) { return false; }
        bool clicked = _globals is not null && plan.GlobalClicks.Count > 0
            && _globals.Apply(plan, hwnd, injector, obs);
        bool pixeled = _globalPixels is not null && plan.GlobalPixels.Count > 0
            && _globalPixels.Apply(plan, hwnd, injector, obs);
        bool keyed = _globalKeys is not null && plan.GlobalKeys.Count > 0
            && _globalKeys.Apply(plan, hwnd, injector, obs);
        return clicked || pixeled || keyed;
    }

    private void SleepWithGlobals(PageActionPlan plan, IntPtr hwnd, IKeyInjector injector, int ms)
    {
        int remaining = Math.Clamp(ms, 0, 10000);
        if (remaining <= 0) { return; }
        if ((_globals is null || plan.GlobalClicks.Count == 0)
            && (_globalPixels is null || plan.GlobalPixels.Count == 0)
            && (_globalKeys is null || plan.GlobalKeys.Count == 0)) { Thread.Sleep(remaining); return; }
        while (remaining > 0)
        {
            int chunk = Math.Min(500, remaining);
            Thread.Sleep(chunk);
            remaining -= chunk;
            ApplyGlobals(plan, hwnd, injector, null);
        }
    }
}

internal sealed class GlobalClickTracker
{
    private readonly long[] _lastClickAt;
    private readonly IFocusProbe _probe;
    private readonly Func<ObserveOutcome?>? _observe;

    public GlobalClickTracker(int count, IFocusProbe? probe = null, Func<ObserveOutcome?>? observe = null)
    {
        _lastClickAt = new long[count];
        _probe = probe ?? new Win32FocusProbe();
        _observe = observe;
    }

    public bool Apply(PageActionPlan plan, IntPtr hwnd, IKeyInjector injector, ObserveOutcome obs)
    {
        if (plan.GlobalClicks.Count == 0 || obs.W <= 0 || obs.H <= 0) { return false; }
        string? page = PageActionExecutor.Recognize(plan, obs.Lines);
        bool clicked = false;
        for (int i = 0; i < plan.GlobalClicks.Count; i++)
        {
            GlobalClickRule rule = plan.GlobalClicks[i];
            if (rule.Anchors.Count == 0) { continue; }
            if (page is not null && rule.ExcludePages.Contains(page, StringComparer.Ordinal)) { continue; }
            if (Environment.TickCount64 - _lastClickAt[i] < Math.Clamp(rule.CooldownMs, 0, 600000)) { continue; }
            IReadOnlyList<OcrLine> lines = InRegion(obs.Lines, obs.W, obs.H, rule.RegionPct);
            foreach (string anchor in rule.Anchors)
            {
                if (McpTools.AnchorPct(lines, anchor, obs.W, obs.H) is not { } pct) { continue; }
                if (rule.DelayMs > 0)
                {
                    Thread.Sleep(rule.DelayMs);
                    ObserveOutcome? fresh = _observe is null ? McpTools.ObserveWindow(plan.Window, null) : _observe();
                    if (fresh is null) { continue; }
                    string? freshPage = PageActionExecutor.Recognize(plan, fresh.Lines);
                    if (freshPage is not null && rule.ExcludePages.Contains(freshPage, StringComparer.Ordinal)) { continue; }
                    IReadOnlyList<OcrLine> freshLines = InRegion(fresh.Lines, fresh.W, fresh.H, rule.RegionPct);
                    if (McpTools.AnchorPct(freshLines, anchor, fresh.W, fresh.H) is not { } delayedPct) { continue; }
                    pct = delayedPct;
                }
                if (!PageActionExecutor.EnsureForeground(hwnd, _probe, out _)) { continue; }
                if (!McpTools.ClickAt(hwnd, pct.Cx, pct.Cy, _probe, injector, out _, out _, out _)) { continue; }
                _lastClickAt[i] = Environment.TickCount64;
                clicked = true;
                break;
            }
        }
        return clicked;
    }

    // 把区域外的行滤掉，再走AnchorPct原有匹配逻辑
    internal static IReadOnlyList<OcrLine> InRegion(
        IReadOnlyList<OcrLine> lines,
        int width,
        int height,
        double[]? region)
    {
        if (region is not { Length: 4 } r || width <= 0 || height <= 0) { return lines; }
        double x = r[0], y = r[1], w = r[2], h = r[3];
        return [.. lines.Where(line =>
        {
            double cx = line.Box.CenterX / width;
            double cy = line.Box.CenterY / height;
            return cx >= x && cx <= x + w && cy >= y && cy <= y + h;
        })];
    }
}

internal sealed class GlobalPixelTracker
{
    private readonly long[] _lastClickAt;
    private readonly IFocusProbe _probe;
    private readonly IPixelSentinel _sentinel = new HsvPixelSentinel();

    public GlobalPixelTracker(int count, IFocusProbe? probe = null)
    {
        _lastClickAt = new long[count];
        _probe = probe ?? new Win32FocusProbe();
    }

    public bool Apply(PageActionPlan plan, IntPtr hwnd, IKeyInjector injector, ObserveOutcome obs, RoiFrame? frame = null)
    {
        if (plan.GlobalPixels.Count == 0) { return false; }
        string? page = PageActionExecutor.Recognize(plan, obs.Lines);
        bool clicked = false;
        for (int i = 0; i < plan.GlobalPixels.Count; i++)
        {
            GlobalPixelRule rule = plan.GlobalPixels[i];
            if (page is not null && rule.ExcludePages.Contains(page, StringComparer.Ordinal)) { continue; }
            if (Environment.TickCount64 - _lastClickAt[i] < Math.Clamp(rule.CooldownMs, 0, 600000)) { continue; }
            frame ??= obs.Frame;
            frame ??= McpTools.CaptureFrame(plan.Window);
            if (frame.Value.Bgra.IsEmpty) { continue; }
            double[] r = rule.RegionPct;
            var roi = new PixelRect(
                (int)Math.Round(r[0] * frame.Value.Width),
                (int)Math.Round(r[1] * frame.Value.Height),
                (int)Math.Round(r[2] * frame.Value.Width),
                (int)Math.Round(r[3] * frame.Value.Height));
            PixelHit hit = _sentinel.Detect(frame.Value, new PixelSpec(
                $"global_pixel_{i}", roi, HsvRange.FromArrays(rule.HsvMin, rule.HsvMax)));
            if (hit.Ratio < rule.MinRatio) { continue; }
            if (!PageActionExecutor.EnsureForeground(hwnd, _probe, out _)) { continue; }
            if (rule.Servo)
            {
                var servo = new ServoController(rule.Gain, rule.DeadzonePct);
                ServoCommand command = servo.SteerNormalized(
                    hit.CentroidX / Math.Max(1, frame.Value.Width),
                    hit.CentroidY / Math.Max(1, frame.Value.Height));
                if (command.InDeadzone) { continue; }
                int limit = Math.Clamp(rule.MaxDx > 0 ? rule.MaxDx : 100, 1, 2000);
                int dx = (int)Math.Round(command.Dx * limit);
                int dy = (int)Math.Round(command.Dy * limit);
                if (!McpTools.MouseMove(hwnd, dx, dy, injector, out _)) { continue; }
            }
            else if (!McpTools.ClickAt(hwnd, rule.AtPct[0], rule.AtPct[1], _probe, injector, out _, out _, out _))
            {
                continue;
            }
            _lastClickAt[i] = Environment.TickCount64;
            clicked = true;
        }
        return clicked;
    }
}

internal sealed class GlobalKeyTracker
{
    private readonly long[] _lastAt;
    private readonly IFocusProbe _probe;

    public GlobalKeyTracker(int count, IFocusProbe? probe = null)
    {
        _lastAt = new long[count];
        _probe = probe ?? new Win32FocusProbe();
    }

    public bool Apply(PageActionPlan plan, IntPtr hwnd, IKeyInjector injector, ObserveOutcome obs)
    {
        if (plan.GlobalKeys.Count == 0) { return false; }
        string? page = PageActionExecutor.Recognize(plan, obs.Lines);
        bool fired = false;
        for (int i = 0; i < plan.GlobalKeys.Count; i++)
        {
            GlobalKeyRule rule = plan.GlobalKeys[i];
            if (rule.Anchors.Count == 0 || string.IsNullOrWhiteSpace(rule.Key)) { continue; }
            if (page is not null && rule.ExcludePages.Contains(page, StringComparer.Ordinal)) { continue; }
            if (Environment.TickCount64 - _lastAt[i] < Math.Clamp(rule.CooldownMs, 0, 600000)) { continue; }
            IReadOnlyList<OcrLine> candidates = GlobalClickTracker.InRegion(
                obs.Lines, obs.W, obs.H, rule.RegionPct);
            bool hit = rule.Anchors.Any(anchor => candidates.Any(line =>
                TextNormalizer.Fold(line.Text).Contains(TextNormalizer.Fold(anchor), StringComparison.Ordinal)));
            if (!hit) { continue; }
            if (!PageActionExecutor.EnsureForeground(hwnd, _probe, out _)) { continue; }
            if (!McpTools.PressKey(hwnd, rule.Key, null, injector, 1, out _)) { continue; }
            _lastAt[i] = Environment.TickCount64;
            fired = true;
        }
        return fired;
    }
}
