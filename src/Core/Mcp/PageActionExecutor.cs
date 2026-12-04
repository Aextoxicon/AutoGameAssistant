using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core.Mcp;

public sealed record PageActionItem(int Iteration, string Title, string Status);

public sealed record PageActionResult(
    bool Success,
    int Iterations,
    IReadOnlyList<PageActionItem> Items,
    string Stopped,
    string? Error = null);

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

    public PageActionResult Run(PageActionPlan plan)
    {
        _globals = new GlobalClickTracker(plan.GlobalClicks.Count);
        _globalPixels = new GlobalPixelTracker(plan.GlobalPixels.Count);
        _globalKeys = new GlobalKeyTracker(plan.GlobalKeys.Count);
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(plan.Window);
        if (hwnd == IntPtr.Zero) { return new PageActionResult(false, 0, [], "window_not_found", "窗口未找到"); }
        if (!WindowFinder.TryActivate(hwnd)) { return new PageActionResult(false, 0, [], "focus_failed", "窗口切不到前台"); }

        var injector = new Win32KeyInjector();
        if (!RunSteps(plan, plan.StartSteps, "start_steps", hwnd, injector, out PageStepStatus startStatus, out string error))
        {
            return new PageActionResult(false, 0, [], "start_failed", error);
        }
        if (startStatus == PageStepStatus.Stop) { return new PageActionResult(true, 0, [], "stopped_by_anchor"); }
        if (plan.Loop is null) { return new PageActionResult(true, 0, [], "completed"); }

        List<PageActionItem> items = [];
        HashSet<string> visited = new(StringComparer.Ordinal);
        string first = "";
        string stopped = "max_iterations";
        bool wrapped = false;
        int newSinceWrap = 0;
        int iterations = 0;
        for (int i = 1; i <= plan.Loop.MaxIterations; i++)
        {
            if (!WaitForPage(plan, hwnd, injector, plan.Loop.Page, out error))
            {
                return new PageActionResult(false, iterations, items, "page_lost", error);
            }
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { return new PageActionResult(false, iterations, items, "capture_failed", "捕获或OCR不可用"); }
            if (ApplyGlobals(plan, hwnd, injector, obs))
            {
                obs = McpTools.ObserveWindow(plan.Window, null);
                if (obs is null) { return new PageActionResult(false, iterations, items, "capture_failed", "捕获或OCR不可用"); }
            }
            iterations++;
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
                if (!RunSteps(plan, plan.Loop.Steps, "loop.steps", hwnd, injector, out PageStepStatus status, out error))
                {
                    items.Add(new PageActionItem(i, fingerprint, "failed"));
                    return new PageActionResult(false, iterations, items, "step_failed", error);
                }
                if (status == PageStepStatus.Stop)
                {
                    items.Add(new PageActionItem(i, fingerprint, "stopped"));
                    return new PageActionResult(true, iterations, items, "stopped_by_anchor");
                }
                items.Add(new PageActionItem(i, fingerprint, status == PageStepStatus.SkipIteration ? "skipped" : "completed"));
            }
            if (i == plan.Loop.MaxIterations) { break; }
            if (plan.Loop.AdvanceSteps.Count > 0)
            {
                if (!RunSteps(plan, plan.Loop.AdvanceSteps, "loop.advance_steps", hwnd, injector, out PageStepStatus advanceStatus, out error)
                    || advanceStatus != PageStepStatus.Continue)
                {
                    return new PageActionResult(false, iterations, items, "advance_failed", error);
                }
            }
            else if (!McpTools.PressKey(hwnd, plan.Loop.NextKey, null, injector, 1, out error))
            {
                return new PageActionResult(false, iterations, items, "input_failed", error);
            }
            if (plan.Loop.RequireAdvanceChange
                && !WaitForFingerprintChange(plan, plan.Loop.Page, fingerprint,
                    () => McpTools.ObserveWindow(plan.Window, null),
                    () => { ApplyGlobals(plan, hwnd, injector, null); }, out error))
            {
                return new PageActionResult(false, iterations, items, "advance_failed", error);
            }
            Thread.Sleep(250);
        }

        if (plan.Loop.ReturnToStart && iterations > 1 && !ReturnToStart(plan, hwnd, injector, first, out error))
        {
            return new PageActionResult(false, iterations, items, "return_failed", error);
        }
        return new PageActionResult(true, iterations, items, stopped);
    }

    internal bool RunSteps(
        PageActionPlan plan,
        IReadOnlyList<PageActionStep> steps,
        string path,
        IntPtr hwnd,
        IKeyInjector injector,
        out PageStepStatus status,
        out string error)
    {
        error = "";
        status = PageStepStatus.Continue;
        for (int i = 0; i < steps.Count; i++)
        {
            PageActionStep step = steps[i];
            status = RunStep(plan, step, hwnd, injector, out error);
            if (status == PageStepStatus.Failed)
            {
                error = $"{path}[{i}] {step.Action}: {error}";
                return false;
            }
            if (status != PageStepStatus.Continue) { return true; }
        }
        return true;
    }

    internal static bool StopIfHit(IReadOnlyList<OcrLine> lines, PageActionStep step)
    {
        IEnumerable<string> targets = step.Anchors.Count > 0
            ? step.Anchors
            : step.Anchor is not null ? [step.Anchor] : [];
        return targets.Any(target => lines.Any(line =>
            TextNormalizer.Fold(line.Text).Contains(TextNormalizer.Fold(target), StringComparison.Ordinal)));
    }

    internal static bool ClickIfHit(IReadOnlyList<OcrLine> lines, PageActionStep step)
    {
        bool hit = StopIfHit(lines, step);
        return step.Unless ? !hit : hit;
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
        if (step.Action is "click" or "click_any" or "click_at" or "click_if" or "close" or "press" or "next" or "back" or "drag" or "mouse_move"
            && !EnsureForeground(hwnd, out error))
        {
            return PageStepStatus.Failed;
        }
        if (step.Action == "stop_if")
        {
            obs ??= McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
            return StopIfHit(obs.Lines, step) ? PageStepStatus.Stop : PageStepStatus.Continue;
        }
        if (step.Action == "skip_iteration_if")
        {
            obs ??= McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
            if (!StopIfHit(obs.Lines, step)) { return PageStepStatus.Continue; }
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
                    if (!McpTools.ClickAt(hwnd, step.AtPct![0], step.AtPct[1], new Win32FocusProbe(), injector, out _, out _, out error))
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
            if (!McpTools.ClickAt(hwnd, step.AtPct![0], step.AtPct[1], new Win32FocusProbe(), injector, out _, out _, out error))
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
        else if (step.Action == "mouse_move")
        {
            if (!McpTools.MouseMove(hwnd, step.Dx, step.Dy, injector, out error))
            {
                return PageStepStatus.Failed;
            }
            SleepWithGlobals(plan, hwnd, injector, step.WaitMs);
        }
        else if (step.Action == "click_if")
        {
            obs ??= McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { error = "捕获失败"; return PageStepStatus.Failed; }
            if (!ClickIfHit(obs.Lines, step)) { return PageStepStatus.Continue; }
            if (!McpTools.ClickAt(hwnd, step.AtPct![0], step.AtPct[1], new Win32FocusProbe(), injector, out _, out _, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "close")
        {
            double[] pct = step.AtPct ?? plan.ClosePct;
            if (pct.Length != 2
                || !McpTools.ClickAt(hwnd, pct[0], pct[1], new Win32FocusProbe(), injector, out _, out _, out error))
            {
                return PageStepStatus.Failed;
            }
        }
        else if (step.Action == "back")
        {
            if (!TryClick(plan.Window, hwnd, "返回", "unique", injector, out _))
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
                if (!TryClick(plan.Window, hwnd, step.Anchor!, step.Selection, injector, out error)) { return PageStepStatus.Failed; }
            }
            else
            {
                bool clicked = false;
                foreach (string anchor in step.Anchors)
                {
                    if (TryClick(plan.Window, hwnd, anchor, step.Selection, injector, out error))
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
        if (!TryClick(plan.Window, hwnd, "返回", "unique", injector, out _))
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
        IntPtr hwnd,
        string anchor,
        string selection,
        IKeyInjector injector,
        out string error)
    {
        error = "";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) { Thread.Sleep(300); }
            ObserveOutcome? obs = McpTools.ObserveWindow(window, null);
            if (obs is null) { error = "捕获失败"; continue; }
            if (McpTools.AnchorPct(obs.Lines, anchor, obs.W, obs.H) is { } pct)
            {
                return McpTools.ClickAt(hwnd, pct.Cx, pct.Cy, new Win32FocusProbe(), injector, out _, out _, out error);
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
                double cx = hit.Value.Box.CenterX / obs.W;
                double cy = hit.Value.Box.CenterY / obs.H;
                return McpTools.ClickAt(hwnd, cx, cy, new Win32FocusProbe(), injector, out _, out _, out error);
            }
            error = $"未找到锚点: {anchor}";
        }
        return false;
    }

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
                    bool hit = StopIfHit(obs.Lines, step);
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

    private static string Fingerprint(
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
        return TextNormalizer.Fold(string.Concat(source.Select(x => x.Text)));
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
            if (!McpTools.ClickAt(hwnd, rule.AtPct[0], rule.AtPct[1], _probe, injector, out _, out _, out _)) { continue; }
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
