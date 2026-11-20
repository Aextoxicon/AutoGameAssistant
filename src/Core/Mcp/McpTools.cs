using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core.Mcp;

// 只暴露确定性能力，坐标由AGA按当前画面算，agent只传锚点文字
public static class McpTools
{
    // 提名→OCR行补坐标→编译IR，unresolved只作警告不阻塞（对齐nominate路径语义）
    public static CompileOutcome CompileFromLines(
        string sourcePath,
        NominationDraft draft,
        IReadOnlyList<OcrLine> ocrLines,
        int frameW,
        int frameH,
        string? outputPath,
        bool force,
        string mode = "merge")
    {
        NominationTranslation translation = NominationTranslator.Translate(draft, ocrLines, frameW, frameH);
        CompilePlan plan = translation.Plan;
        if (plan.AddElements.Count == 0 && plan.AddLoops.Count == 0)
        {
            return CompileOutcome.Fail("没有命中任何锚点：确认窗口文字含目标锚点，或检查 steps 的 anchor");
        }

        LoadResult load = ConfigLoader.Load(sourcePath);
        if (!load.Success || load.Config is null)
        {
            return CompileOutcome.Fail(load.Errors.FirstOrDefault() ?? "源配置加载失败");
        }

        if (mode is not ("merge" or "replace" or "loops"))
        {
            return CompileOutcome.Fail("mode 只能是 merge、replace 或 loops");
        }

        if (mode == "loops" && plan.AddLoops.Count == 0)
        {
            return CompileOutcome.Fail("loops 模式需要至少一个新 loop");
        }

        GameConfig baseline = load.Config;
        IrSelection selection;
        if (mode == "replace")
        {
            selection = IrCompiler.FromPlan(plan);
            selection = IrCompiler.EnsureLoopOrder(selection, out _);
        }
        else
        {
            List<string> loopOrder = [.. baseline.Loop.Select(x => x.Id)];
            PlanMerger.DropReplacedLoops(baseline, plan);
            CompilePlan merged = PlanMerger.Merge(plan, baseline);
            merged = RestoreLoopOrder(merged, loopOrder, plan);
            selection = IrCompiler.FromPlan(merged);
        }

        string output = outputPath ?? DefaultOutputPath(sourcePath);
        CompileResult result = IrCompiler.Compile(baseline, selection, output, force);
        return new CompileOutcome(
            result.Success, result.Path, result.Config, result.Errors, translation.Unresolved);
    }

    // 源配置同名加ir后缀，与CLI的compile-ir输出约定一致
    private static string DefaultOutputPath(string sourcePath)
    {
        string name = Path.GetFileName(sourcePath);
        if (name.EndsWith(".ir.json", StringComparison.OrdinalIgnoreCase)) { return sourcePath; }
        return Path.Combine(
            Path.GetDirectoryName(sourcePath)!, Path.GetFileNameWithoutExtension(name) + ".ir.json");
    }

    // 同名loop替换后留在原位置，新loop追加到末尾
    private static CompilePlan RestoreLoopOrder(
        CompilePlan merged, IReadOnlyList<string> originalOrder, CompilePlan incoming)
    {
        HashSet<string> replaced = incoming.AddLoops.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        List<string> order = [];
        foreach (string id in originalOrder)
        {
            if (replaced.Contains(id) || merged.Loops.Contains(id, StringComparer.Ordinal)) { order.Add(id); }
        }
        foreach (LoopDef loop in merged.AddLoops)
        {
            if (!order.Contains(loop.Id, StringComparer.Ordinal)) { order.Add(loop.Id); }
        }
        merged.Loops = order;
        return merged;
    }

    // 抓窗口一帧给取色/截图用，等不到帧返回default
    public static RoiFrame CaptureFrame(string title)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero) { return default; }

        using var capture = new WgcCaptureBackend(hwnd);
        if (!capture.Available) { return default; }

        RoiFrame frame = default;
        for (int i = 0; i < 50; i++)
        {
            Thread.Sleep(20);
            frame = capture.ReadRoi("screen", i);
            if (frame.Bgra.Length > 0) { break; }
        }

        return frame;
    }

    // 窗口标题→整帧OCR行(text+pct)，可选存BMP原图，失败返回null
    public static ObserveOutcome? ObserveWindow(
        string title,
        string? lang,
        string? snapshotPath = null,
        GameConfig? config = null)
    {
        RoiFrame frame = CaptureFrame(title);
        if (frame.Bgra.Length == 0) { return null; }

        IOcrSource ocr = OcrSourceFactory.Create(config);
        if (!ocr.Available) { return null; }

        string? snapshot = null;
        string? snapshotError = null;
        if (!string.IsNullOrWhiteSpace(snapshotPath))
        {
            try
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(snapshotPath));
                if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); }
                FrameImage.SaveBmp(snapshotPath, frame);
                snapshot = snapshotPath;
            }
            catch (Exception ex)
            {
                snapshotError = ex.Message;
            }
        }

        List<OcrLine> lines = [.. ocr.Read(frame, new OcrReadSpec(lang, 0, 0, 0, 0))];
        PageRecognition? page = config is null || config.Pages.Count == 0
            ? null
            : PageMatcher.Match(lines, config.Pages, config.CoordinateTable, frame.Width, frame.Height);
        return new ObserveOutcome(
            frame.Width, frame.Height, lines, snapshot, snapshotError, FrameSignals.Analyze(frame), page);
    }

    public static PlanRunOutcome RunTaskPlan(TaskPlan plan)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(plan.Window);
        if (hwnd == IntPtr.Zero) { return new PlanRunOutcome(false, 0, [], "window_not_found", "窗口未找到"); }
        if (!WindowFinder.TryActivate(hwnd)) { return new PlanRunOutcome(false, 0, [], "focus_failed", "窗口切不到前台"); }

        var injector = new Win32KeyInjector();
        List<PlanClaim> claims = [];
        string previous = "";
        string stopped = "max_cards";
        int same = 0;
        int scanned = 0;
        int moved = 0;
        for (int card = 1; card <= plan.MaxCards; card++)
        {
            ObserveOutcome? obs = ObserveWindow(plan.Window, null);
            if (obs is null) { return new PlanRunOutcome(false, scanned, claims, "capture_failed", "捕获或OCR不可用"); }
            scanned++;
            string fingerprint = TaskPlanCompiler.Fingerprint(obs.Lines, obs.W, obs.H);
            if (card > 1 && fingerprint == previous && plan.StopAfterSame > 0)
            {
                same++;
                if (same >= plan.StopAfterSame)
                {
                    stopped = "same_card";
                    break;
                }
            }
            else
            {
                same = 0;
            }

            IReadOnlyList<PlanAnchorHit> hits = TaskPlanCompiler.FindClaims(
                obs.Lines, plan.ClaimAnchors, obs.W, obs.H);
            if (hits.Count > 0 && fingerprint != previous)
            {
                claims.Add(new PlanClaim(card, TaskPlanCompiler.Title(obs.Lines, obs.W, obs.H), hits));
            }
            previous = fingerprint;
            if (card == plan.MaxCards) { break; }
            if (!PressKey(hwnd, plan.NextKey, null, injector, 1, out string error))
            {
                return new PlanRunOutcome(false, scanned, claims, "input_failed", error);
            }
            Thread.Sleep(250);
            moved++;
        }

        if (plan.ReturnToStart && moved > 0)
        {
            for (int i = 0; i < moved; i++)
            {
                if (!PressKey(hwnd, plan.BackKey, null, injector, 1, out string error))
                {
                    return new PlanRunOutcome(false, scanned, claims, "return_failed", error);
                }
                Thread.Sleep(80);
            }
        }
        return new PlanRunOutcome(true, scanned, claims, stopped);
    }

    // 帧内一块方形区域取色，返回可粘贴的哨兵片段，供harness指认颜色锚点
    public static PickOutcome? PickFromFrame(RoiFrame frame, int centerX, int centerY, int radius)
    {
        if (frame.Bgra.Length == 0 || frame.Width <= 0 || frame.Height <= 0) { return null; }

        int size = Math.Max(1, radius);
        int x = Math.Clamp(centerX - size, 0, frame.Width - 1);
        int y = Math.Clamp(centerY - size, 0, frame.Height - 1);
        int w = Math.Min(size * 2, frame.Width - x);
        int h = Math.Min(size * 2, frame.Height - y);

        var rect = new PixelRect(x, y, w, h);
        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, rect);
        if (sampled is null) { return null; }

        double[] pct = rect.ToPct(frame.Width, frame.Height);
        return new PickOutcome(frame.Width, frame.Height, x, y, w, h, pct, sampled);
    }

    // 短词形近歧义大（取消/确定这类）不启用模糊匹配
    private const int MinFuzzyLength = 4;
    private const int MaxAnchorDistance = 1;
    // 子串匹配至少两个字符，单字太容易撞上一堆无关行
    private const int MinSubstringLength = 2;

    // 锚点文字到客户区归一化中心，精确等值优先，再唯一子串，最后编辑距离不超过Max的唯一最佳
    // 统一用Fold比对，否则中英混排带空格的OCR行永远等不上
    public static (double Cx, double Cy)? AnchorPct(IReadOnlyList<OcrLine> lines, string anchor, int w, int h)
    {
        if (w <= 0 || h <= 0 || anchor.Length == 0) { return null; }
        string target = TextNormalizer.Fold(anchor);
        if (target.Length == 0) { return null; }

        foreach (OcrLine line in lines)
        {
            if (TextNormalizer.Fold(line.Text) == target)
            {
                return CenterPct(line, w, h);
            }
        }

        // 整行没抄全时只接受唯一子串，多处命中交给模糊匹配判定
        if (target.Length >= MinSubstringLength)
        {
            OcrLine? contained = null;
            int hits = 0;
            foreach (OcrLine line in lines)
            {
                if (!TextNormalizer.Fold(line.Text).Contains(target, StringComparison.Ordinal)) { continue; }
                hits++;
                contained ??= line;
            }

            if (hits == 1 && contained is not null) { return CenterPct(contained.Value, w, h); }
        }

        if (target.Length < MinFuzzyLength) { return null; }

        int best = int.MaxValue;
        OcrLine? bestLine = null;
        int ties = 0;
        foreach (OcrLine line in lines)
        {
            string text = TextNormalizer.Fold(line.Text);
            if (text.Length == 0 || Math.Abs(text.Length - target.Length) > MaxAnchorDistance) { continue; }
            int d = TextNormalizer.Levenshtein(target, text);
            if (d > MaxAnchorDistance) { continue; }
            if (d < best) { best = d; bestLine = line; ties = 1; }
            else if (d == best) { ties++; }
        }

        if (bestLine is null || ties > 1) { return null; }
        return CenterPct(bestLine.Value, w, h);
    }

    private static (double Cx, double Cy) CenterPct(OcrLine line, int w, int h)
    {
        OcrBox box = line.Box;
        double cx = Math.Clamp((box.X + box.Width / 2.0) / w, 0, 1);
        double cy = Math.Clamp((box.Y + box.Height / 2.0) / h, 0, 1);
        return (cx, cy);
    }

    // 锚点文字→pct→屏幕坐标→SendInput，注入探针与注入器可测
    public static bool Click(
        string title,
        string anchor,
        int w,
        int h,
        IReadOnlyList<OcrLine> lines,
        IFocusProbe probe,
        IKeyInjector injector,
        out int screenX,
        out int screenY,
        out string error)
    {
        screenX = 0;
        screenY = 0;
        error = "";

        (double Cx, double Cy)? pct = AnchorPct(lines, anchor, w, h);
        if (pct is null)
        {
            error = $"锚点「{anchor}」不在当前画面里";
            return false;
        }

        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero)
        {
            error = $"未找到窗口(标题含 '{title}')";
            return false;
        }

        return ClickAt(hwnd, pct.Value.Cx, pct.Value.Cy, probe, injector, out screenX, out screenY, out error);
    }

    // 客户区pct→屏幕坐标→点击，不碰窗口查找，测试可注入任意hwnd
    public static bool ClickAt(
        IntPtr hwnd,
        double cx,
        double cy,
        IFocusProbe probe,
        IKeyInjector injector,
        out int screenX,
        out int screenY,
        out string error)
    {
        screenX = 0;
        screenY = 0;
        error = "";

        if (!probe.TryClientPoint(hwnd, cx, cy, out screenX, out screenY))
        {
            error = "锚点pct转屏幕坐标失败";
            return false;
        }

        if (!injector.SendClick(screenX, screenY))
        {
            error = "SendInput点击失败";
            return false;
        }

        return true;
    }

    // verb→key_map→SendInput，keyMap为null时只按verb名直发（单字符键）
    public static bool Press(
        string title,
        string verb,
        IReadOnlyDictionary<string, string>? keyMap,
        IKeyInjector injector,
        int times,
        out string error)
    {
        error = "";

        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero)
        {
            error = $"未找到窗口(标题含 '{title}')";
            return false;
        }

        return PressKey(hwnd, verb, keyMap, injector, times, out error);
    }

    // verb→键码→Send，不碰窗口查找
    public static bool PressKey(
        IntPtr hwnd,
        string verb,
        IReadOnlyDictionary<string, string>? keyMap,
        IKeyInjector injector,
        int times,
        out string error)
    {
        error = "";
        _ = hwnd;

        string key = keyMap is not null && keyMap.TryGetValue(verb, out string? mapped)
            ? mapped
            : verb;
        if (KeyNames.TryParseWheel(key, out int delta))
        {
            if (!injector.SendScroll(delta, Math.Max(1, times)))
            {
                error = "SendInput滚轮失败";
                return false;
            }

            return true;
        }

        if (!KeyNames.TryParse(key, out int vk))
        {
            error = $"动作 {verb} 映射到键 {key} 无法解析";
            return false;
        }

        if (!injector.Send(vk, 20, 1))
        {
            error = "SendInput按键失败";
            return false;
        }

        return true;
    }
}

// 路径/配置/错误列表+未命中锚点警告
public sealed record CompileOutcome(
    bool Success,
    string? Path,
    GameConfig? Config,
    IReadOnlyList<string> Errors,
    IReadOnlyList<UnresolvedAnchor> Unresolved)
{
    public static CompileOutcome Fail(string error) => new(false, null, null, [error], []);
}

// 窗口观察结果，snapshot为实际写入路径，snapshot_error为写盘失败原因
// signal为帧特征，lines为空时靠它区分splash与无文字界面
public sealed record ObserveOutcome(
    int W,
    int H,
    List<OcrLine> Lines,
    string? Snapshot,
    string? SnapshotError,
    FrameSignal? Signal = null,
    PageRecognition? Page = null);

public sealed record PlanClaim(int Card, string Title, IReadOnlyList<PlanAnchorHit> Hits);

public sealed record PlanRunOutcome(
    bool Success,
    int Scanned,
    IReadOnlyList<PlanClaim> Claims,
    string Stopped,
    string? Error = null);

// 帧内取色结果，Pct是裁剪后的实际区域，Sample含HSV区间与纯度
public sealed record PickOutcome(
    int W,
    int H,
    int RectX,
    int RectY,
    int RectW,
    int RectH,
    double[] Pct,
    ColorSampler.Sampled Sample);
