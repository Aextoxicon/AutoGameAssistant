using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core.Mcp;

public sealed record PageActionItem(int Iteration, string Title, string Status);

public sealed record PageActionResult(
    bool Success,
    int Iterations,
    IReadOnlyList<PageActionItem> Items,
    string Stopped,
    string? Error = null);

public sealed class PageActionExecutor
{
    public PageActionResult Run(PageActionPlan plan)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(plan.Window);
        if (hwnd == IntPtr.Zero) { return new PageActionResult(false, 0, [], "window_not_found", "窗口未找到"); }
        if (!WindowFinder.TryActivate(hwnd)) { return new PageActionResult(false, 0, [], "focus_failed", "窗口切不到前台"); }

        var injector = new Win32KeyInjector();
        if (!RunSteps(plan, plan.StartSteps, hwnd, injector, out string error))
        {
            return new PageActionResult(false, 0, [], "start_failed", error);
        }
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
            if (!WaitForPage(plan, plan.Loop.Page, out error))
            {
                return new PageActionResult(false, iterations, items, "page_lost", error);
            }
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is null) { return new PageActionResult(false, iterations, items, "capture_failed", "捕获或OCR不可用"); }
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
                if (!RunSteps(plan, plan.Loop.Steps, hwnd, injector, out error))
                {
                    items.Add(new PageActionItem(i, fingerprint, "failed"));
                    return new PageActionResult(false, iterations, items, "step_failed", error);
                }
                items.Add(new PageActionItem(i, fingerprint, "completed"));
            }
            if (i == plan.Loop.MaxIterations) { break; }
            if (!McpTools.PressKey(hwnd, plan.Loop.NextKey, null, injector, 1, out error))
            {
                return new PageActionResult(false, iterations, items, "input_failed", error);
            }
            Thread.Sleep(250);
        }

        if (plan.Loop.ReturnToStart && iterations > 1 && !ReturnToStart(plan, hwnd, injector, first, out error))
        {
            return new PageActionResult(false, iterations, items, "return_failed", error);
        }
        return new PageActionResult(true, iterations, items, stopped);
    }

    private static bool RunSteps(
        PageActionPlan plan,
        IReadOnlyList<PageActionStep> steps,
        IntPtr hwnd,
        IKeyInjector injector,
        out string error)
    {
        error = "";
        foreach (PageActionStep step in steps)
        {
            if (!RunStep(plan, step, hwnd, injector, out error)) { return false; }
        }
        return true;
    }

    private static bool RunStep(
        PageActionPlan plan,
        PageActionStep step,
        IntPtr hwnd,
        IKeyInjector injector,
        out string error)
    {
        error = "";
        if (step.SkipIfPage is not null)
        {
            ObserveOutcome? current = McpTools.ObserveWindow(plan.Window, null);
            if (current is not null && Recognize(plan, current.Lines) == step.SkipIfPage) { return true; }
        }
        if (step.Action == "wait")
        {
            Thread.Sleep(Math.Clamp(step.WaitMs, 0, 10000));
            return true;
        }
        if (step.Action == "press" || step.Action == "next")
        {
            if (!McpTools.PressKey(hwnd, step.Key!, null, injector, Math.Max(1, step.Times), out error)) { return false; }
        }
        else if (step.Action == "back")
        {
            if (!TryClick(plan.Window, hwnd, "返回", "unique", injector, out _))
            {
                double[] pct = step.BackPct ?? [0.91, 0.96];
                if (pct.Length != 2
                    || !McpTools.ClickAt(hwnd, pct[0], pct[1], new Win32FocusProbe(), injector, out _, out _, out error))
                {
                    return false;
                }
            }
        }
        else
        {
            if (step.Action == "click")
            {
                if (!TryClick(plan.Window, hwnd, step.Anchor!, step.Selection, injector, out error)) { return false; }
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
                    if (step.Optional) { return true; }
                    error = $"未命中锚点: {string.Join(",", step.Anchors)}";
                    return false;
                }
            }
        }

        if (step.Expect is not null && !WaitForPage(plan, step.Expect, out error)) { return false; }
        Thread.Sleep(Math.Clamp(step.WaitMs, 0, 10000));
        return true;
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
        ObserveOutcome? obs = McpTools.ObserveWindow(window, null);
        if (obs is null) { error = "捕获失败"; return false; }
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
        if (hit is null) { return false; }
        double cx = hit.Value.Box.CenterX / obs.W;
        double cy = hit.Value.Box.CenterY / obs.H;
        return McpTools.ClickAt(hwnd, cx, cy, new Win32FocusProbe(), injector, out _, out _, out error);
    }

    private static bool WaitForPage(PageActionPlan plan, string pageId, out string error)
    {
        error = "";
        for (int i = 0; i < 20; i++)
        {
            ObserveOutcome? obs = McpTools.ObserveWindow(plan.Window, null);
            if (obs is not null && Recognize(plan, obs.Lines) == pageId) { return true; }
            Thread.Sleep(300);
        }
        error = $"未进入页面: {pageId}";
        return false;
    }

    private static string? Recognize(PageActionPlan plan, IReadOnlyList<OcrLine> lines)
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

    private static bool ReturnToStart(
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
            if (obs is not null && Fingerprint(plan, plan.Loop.Page, obs.Lines, obs.W, obs.H) == first) { return true; }
            if (!McpTools.PressKey(hwnd, plan.Loop.BackKey, null, injector, 1, out error)) { return false; }
            Thread.Sleep(150);
        }
        error = "无法回到起始项";
        return false;
    }
}
