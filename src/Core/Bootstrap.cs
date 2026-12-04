using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Mcp;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
using AutoGameAssistant.Core.Spatial;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

namespace AutoGameAssistant.Core;

public static class Bootstrap
{
    public static int Run(string[] args)
    {
        CliOptions options = Cli.Parse(args);
        if (options.ShowHelp || args.Length == 0)
        {
            Cli.PrintHelp();
            return 0;
        }

        if (options.Interactive)
        {
            return InteractiveShell.Run();
        }

        if (options.Mcp)
        {
            return McpServer.Run(Console.In, Console.Out);
        }

        if (options.SupervisePlanPath is not null)
        {
            if (string.IsNullOrWhiteSpace(options.JobDir))
            {
                Console.Error.WriteLine("--supervise-plan 需要 --job-dir <path>");
                return 64;
            }
            return PlanJob.Supervise(options.SupervisePlanPath, options.JobDir, options.MaxItems, options.Until);
        }

        if (options.RunPlanPath is not null)
        {
            return RunPlan(options.RunPlanPath);
        }

        // native日志跟随trace开关，进程级设置一次，早于任何wgc_create
        try
        {
            WgcNative.wgc_set_verbose(options.TracePath is null ? 0 : 1);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        if (options.AskPrompt)
        {
            return RunAsk(options.ConfigPath, options.EpisodeWindow, options.Lang);
        }

        if (options.Compile is not null)
        {
            return RunCompileIr(options.Compile, options.Force);
        }

        if (options.RecoverTemplate is not null)
        {
            return RunRecoverTemplate(
                options.RecoverTemplate, options.OutPath, options.Force, options.Template);
        }

        if (options.PickPath is not null)
        {
            return RunPick(options.PickPath, options.PickAt, options.PickRadius);
        }

        if (options.SpatialFramePath is not null)
        {
            return RunSpatial(options.SpatialFramePath, options.SpatialGain, options.SpatialTol);
        }

        if (options.SpatialWindowTitle is not null)
        {
            RoiFrame liveFrame = McpTools.CaptureFrame(options.SpatialWindowTitle);
            if (liveFrame.Bgra.Length == 0)
            {
                Console.Error.WriteLine("窗口未找到或捕获不可用");
                return 1;
            }

            return RunSpatialReading(liveFrame, options.SpatialGain, options.SpatialTol);
        }

        if (options.InitGame is not null)
        {
            return RunInit(options.InitGame, options.GameName, options.Force, options.Template);
        }

        if (options.ShowList)
        {
            Cli.PrintCatalog();
            return 0;
        }

        if (options.ShowDeps)
        {
            Cli.PrintDependencies(DependencyProbe.Runtime());
            return 0;
        }

        if (options.ListWindows)
        {
            Cli.PrintWindows(WindowFinder.ListVisible());
            return 0;
        }

        if (options.ReadWindow is not null)
        {
            return RunRead(options.ReadWindow, options.Lang, options.Roi, options.SnapshotPath);
        }

        if (options.ObserveWindow is not null)
        {
            return RunObserve(
                options.ObserveWindow, options.ConfigPath, options.Lang,
                options.Ticks, options.OutPath, options.SnapshotPath, options.OnlyChanged);
        }

        if (options.CaptureWindow is not null)
        {
            return RunCaptureSmoke(options.CaptureWindow, options.Ticks);
        }

        if (options.NominateGoal is not null)
        {
            return RunNominate(
                options.NominateGoal, options.NominateGame, options.ModelDir,
                options.ModelPort, options.NominateWindow, options.Lang,
                options.ConfigPath, options.Force);
        }

        if (options.RecordGoal is not null)
        {
            return RunRecord(
                options.RecordGoal, options.RecordWindow ?? "", options.NominateGame,
                options.ModelDir, options.ModelPort, options.Lang, options.Force);
        }

        if (string.IsNullOrWhiteSpace(options.ConfigPath))
        {
            Console.Error.WriteLine("缺少 --config <path>");
            return 64;
        }

        LoadResult load = ConfigLoader.Load(options.ConfigPath);
        if (!load.Success || load.Config is null)
        {
            Cli.PrintErrors(load.Errors);
            return 65;
        }

        Cli.PrintStage(1, $"config    {load.NormalForm.Length} bytes");

        IReadOnlyList<string> errors = ConfigValidator.Validate(load.Config, requireContent: true);
        if (errors.Count > 0)
        {
            Cli.PrintErrors(errors);
            return 66;
        }

        Cli.PrintStage(2, "validate  ok");
        IReadOnlyList<string> unbacked = FailureCodes.Unbacked(load.Config.FailurePolicy.ErrorCodes);
        if (unbacked.Count > 0)
        {
            Console.Error.WriteLine(
                $"提示：以下错误码当前无代码产出，分诊规则不会触发: {string.Join(", ", unbacked)}");
        }

        IReadOnlyList<string> negativeExpects = ConfigValidator.NegativeExpectations(load.Config);
        if (negativeExpects.Count > 0)
        {
            Console.Error.WriteLine(
                $"提示：以下断言用负向证据(negate/SignalAbsent)，转场帧易假通过已按Warn处理，建议改验目标界面正向证据: {string.Join(", ", negativeExpects)}");
        }

        IReadOnlyList<TriageClass> unimplemented = Triage.UnimplementedClasses(load.Config);
        if (unimplemented.Count > 0)
        {
            Console.Error.WriteLine(
                $"提示：以下分诊类别当前无判据实现，规则不会命中: {string.Join(", ", unimplemented)}");
        }

        if (ConfigValidator.UnresolvedFallback(load.Config) is { } unresolvedFallback)
        {
            Console.Error.WriteLine(
                $"提示：fallback_defensive={unresolvedFallback} 在环表里找不到，断言失败时会安全挂起(fallback_unavailable)");
        }

        if (options.CheckOnly)
        {
            Console.WriteLine("ok");
            return 0;
        }

        BuildManifest manifest = ConfigCompiler.Compile(
            load.Config, load.ContentHash, DateTime.UtcNow.ToString("O"));
        Cli.PrintStage(3, $"compile   excluded={manifest.ExcludedHypotheses}");

        try
        {
            if (options.NormalPath is not null)
            {
                string? parent = Path.GetDirectoryName(Path.GetFullPath(options.NormalPath));
                if (parent is not null)
                {
                    Directory.CreateDirectory(parent);
                }

                File.WriteAllBytes(options.NormalPath, load.NormalForm);
            }

            if (options.BuildDir is not null)
            {
                Directory.CreateDirectory(options.BuildDir);
                File.WriteAllBytes(
                    Path.Combine(options.BuildDir, "manifest.json"),
                    ConfigLoader.Normalize(manifest));
            }
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"写入失败: {e.Message}");
            return 70;
        }

        bool wroteArtifact = options.NormalPath is not null || options.BuildDir is not null;
        Cli.PrintStage(4, wroteArtifact ? "artifact  written" : "artifact  skipped");

        ITraceSink trace = options.TracePath is null
            ? new NullTraceSink()
            : new JsonlTraceSink(options.TracePath);
        // 记录层在内，节流层在外，回放校验用内层的真实动作序列
        RecordingActionSink recorder = new();

        (IFrameSource? source, WgcCaptureBackend? capture, IntPtr target, string? liveError) =
            options.EpisodeWindow is null
                ? (null, null, IntPtr.Zero, null)
                : BuildLiveSource(options.EpisodeWindow, load.Config, options.Lang);
        if (liveError is not null)
        {
            Console.Error.WriteLine(liveError);
            return 68;
        }

        if (options.Arm && target == IntPtr.Zero)
        {
            Console.Error.WriteLine("--arm 需要 --window <标题>：没目标窗口就没有该收到按键的对象");
            return 64;
        }

        // 由ArmActionSink决定记不记
        IActionSink outlet = options.Arm
            ? new ArmActionSink(
                new SendInputActionSink(target, load.Config.CoordinateTable.KeyMap), recorder)
            : recorder;
        var actions = new ThrottledActionSink(outlet, load.Config.Action, SeedFrom(load.ContentHash));

        if (options.Arm && !WindowFinder.TryActivate(target))
        {
            Console.Error.WriteLine("警告：目标窗口未在前台，发键会被前台校验拦下(记 not_foreground)");
        }

        bool live = source is not null;
        var context = new EpisodeContext
        {
            Config = load.Config,
            Manifest = manifest,
            Frames = source ?? new FakeFrameSource(),
            // 真实窗口的证据源自己就是探测器，桩链在这里只会多产四条无意义的Warn
            Detectors = live ? NullDetectorChain.Instance : new DetectorChain(),
            Session = SessionState.FromEscalation(load.Config.FailurePolicy.Escalation),
            Actions = actions,
            Trace = trace,
            LoopId = options.LoopId ?? ""
        };
        IReadOnlyList<DependencyCall> calls = DependencyProbe.Runtime();
        Cli.PrintStage(5, live
            ? $"runtime   live frame ({options.EpisodeWindow}){(options.Arm ? " armed" : "")} + {calls.Count} probes"
            : $"runtime   fake frame + 4 probes + throttled sink, probes={calls.Count}");

        EpisodeResult result;
        RoiFrame? stoppedFrame = null;
        try
        {
            result = new TickLoop().Run(context, options.Ticks);
            // 停机这一刻capture还活着，按需取一帧存证，热路径平时不搬像素
            if (capture is not null && result.Failure.StopReason is not null)
            {
                RoiFrame shot = capture.ReadRoi("screen", result.Ticks);
                if (shot.Bgra.Length > 0) { stoppedFrame = shot; }
            }
        }
        finally
        {
            capture?.Dispose();
        }

        (trace as IDisposable)?.Dispose();
        Cli.PrintStage(6, $"episode   ticks={result.Ticks} actions={result.Actions} "
            + $"throttled={actions.Rejected} suspended={result.Suspended}");

        bool replayOk = TextReplay.Verify(load.Config, result.Events, recorder.Recorded);
        IReadOnlyList<TriageHit> hits = Triage.Classify(load.Config, result.Failure, replayOk);
        result = result with { Failure = result.Failure with { Triage = hits } };
        Cli.PrintStage(7, $"replay    {(replayOk ? "match" : "MISMATCH")}");

        Cli.PrintSummary(load, result, replayOk);

        // 停下来了就把证据留在原地，离线重编不用重跑一遍去复现
        // 热路径不再缓存整帧，停机时按需取的那帧在stoppedFrame里
        RoiFrame? dumpFrame = stoppedFrame ?? source?.LastImage;
        if (FailureDump.Save(
                "build/failures", DateTime.Now, options.ConfigPath ?? "",
                options.TracePath, result, dumpFrame, replayOk) is { } dumpDir)
        {
            Console.WriteLine($"  fail-dump {dumpDir}");
        }

        int exitCode = ExitCodes.For(result.Failure, replayOk);
        Console.WriteLine($"  exit      {exitCode}");
        return exitCode;
    }

    // 离线帧跑一次小地图空间读数，先验算法再上真机
    private static int RunSpatial(string bmpPath, double gain, double tol)
    {
        RoiFrame frame;
        try { frame = FrameImage.LoadBmp(bmpPath); }
        catch (IOException e)
        {
            Console.Error.WriteLine($"读取截图失败: {e.Message}");
            return 77;
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine($"截图格式不支持: {e.Message}");
            return 77;
        }

        return RunSpatialReading(frame, gain, tol);
    }

    private static int RunSpatialReading(RoiFrame frame, double gain, double tol)
    {
        var options = new SpatialOptions(GainDegPerPx: gain, TolDeg: tol);
        SpatialReading? reading = MinimapSpatial.Measure(frame, options);
        if (reading is null)
        {
            Console.WriteLine("{\"ok\":false,\"error\":\"arrow_not_found\"}");
            return 1;
        }

        string action = MinimapSpatial.Decide(reading, options);
        double turnSource = action == "turn_to_open" ? reading.OpenDirDeg : reading.Err ?? 0;
        int dx = action == "walk" ? 0 : MinimapSpatial.TurnDx(turnSource, gain);

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", true);
            w.WriteString("action", action);
            w.WriteNumber("dx", dx);
            w.WriteNumber("heading", Math.Round(reading.Heading, 1));
            WriteOpt(w, "bearing", reading.Bearing);
            WriteOpt(w, "err", reading.Err);
            w.WriteNumber("along_px", Math.Round(reading.AlongPx, 1));
            WriteOpt(w, "lateral_px", reading.LateralPx);
            w.WriteNumber("clearance_px", reading.ClearancePx);
            w.WriteString("blocked_by", reading.BlockedBy);
            w.WriteNumber("open_dir_deg", reading.OpenDirDeg);
            w.WriteNumber("open_clearance_px", reading.OpenClearancePx);
            w.WriteEndObject();
        }

        Console.WriteLine(Encoding.UTF8.GetString(stream.ToArray()));
        return 0;
    }

    private static void WriteOpt(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } v) { writer.WriteNumber(name, Math.Round(v, 1)); }
        else { writer.WriteNull(name); }
    }

    // 从截图采样一块区域的颜色，直接给出可粘贴的哨兵配置
    private static int RunPick(string bmpPath, string? at, int radius)
    {
        RoiFrame frame;
        try { frame = FrameImage.LoadBmp(bmpPath); }
        catch (IOException e)
        {
            Console.Error.WriteLine($"读取截图失败: {e.Message}");
            return 77;
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine($"截图格式不支持: {e.Message}");
            return 77;
        }

        PixelRect rect;
        if (string.IsNullOrWhiteSpace(at))
        {
            // 不手输坐标就弹窗点选，点在缩放显示上，内部换回原图像素
            (int X, int Y)? picked = PointPicker.Show(frame);
            if (picked is null)
            {
                Console.WriteLine("已取消，未采样");
                return 0;
            }

            int size = Math.Max(1, radius);
            rect = new PixelRect(picked.Value.X - size, picked.Value.Y - size, size * 2, size * 2);
            Console.WriteLine($"已点选 ({picked.Value.X}, {picked.Value.Y})");
        }
        else
        {
            string[] parts = at.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 2
                || !int.TryParse(parts[0], out int cx)
                || !int.TryParse(parts[1], out int cy))
            {
                Console.Error.WriteLine("--at 需写成 x,y 像素坐标");
                return 77;
            }

            int size = Math.Max(1, radius);
            rect = new PixelRect(cx - size, cy - size, size * 2, size * 2);
        }

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, rect);
        if (sampled is null)
        {
            Console.Error.WriteLine(
                "这块区域没有稳定的彩色像素（太暗或太灰），换个位置或放大半径");
            return 78;
        }

        double pctX = Math.Round((double)rect.X / frame.Width, 4);
        double pctY = Math.Round((double)rect.Y / frame.Height, 4);
        double pctW = Math.Round((double)rect.W / frame.Width, 4);
        double pctH = Math.Round((double)rect.H / frame.Height, 4);
        double minRatio = ColorSampler.SuggestMinRatio(sampled.Ratio);

        Cli.PrintStage(1, $"sample    {frame.Width}×{frame.Height} 区域 {rect.X},{rect.Y} {rect.W}×{rect.H}");
        Console.WriteLine($"有效像素 {sampled.Samples}  占比 {sampled.Ratio:P1}");
        Console.WriteLine($"H {sampled.HsvMin[0]:F4}~{sampled.HsvMax[0]:F4}  "
            + $"S {sampled.HsvMin[1]:F4}~{sampled.HsvMax[1]:F4}  "
            + $"V {sampled.HsvMin[2]:F4}~{sampled.HsvMax[2]:F4}");
        if (sampled.IsTooWide)
            {
            Console.Error.WriteLine(
                $"警告：区间过宽（S跨度 {sampled.SSpread:F2} / {ColorSampler.MaxSaturationSpread:F2}，"
                + $"V跨度 {sampled.VSpread:F2} / {ColorSampler.MaxValueSpread:F2}，"
                + $"H内点 {sampled.HueInlierRatio:P0} / {ColorSampler.MinHueInlierRatio:P0}），"
                + "疑似渐变或混杂背景，不建议做哨兵");
        }

        Console.WriteLine();
        Console.WriteLine("配置片段（id 自己改成有意义的）:");
        Console.WriteLine($"  coordinate_table.rois      {{ \"id\": \"picked\", \"pct\": [{pctX}, {pctY}, {pctW}, {pctH}] }}");
        Console.WriteLine($"  coordinate_table.sentinels {{ \"id\": \"picked_on\", \"roi_ref\": \"picked\", "
            + $"\"hsv_min\": [{sampled.HsvMin[0]}, {sampled.HsvMin[1]}, {sampled.HsvMin[2]}], "
            + $"\"hsv_max\": [{sampled.HsvMax[0]}, {sampled.HsvMax[1]}, {sampled.HsvMax[2]}], "
            + $"\"min_ratio\": {minRatio} }}");
        return 0;
    }

    private static int RunInit(string slug, string? displayName, bool force, string? templateName)
    {
        string template = ConfigInitializer.FindTemplate(AppContext.BaseDirectory, templateName);
        if (template.Length == 0)
        {
            Console.Error.WriteLine($"找不到模板 config/{templateName ?? ConfigInitializer.TemplateName}");
            return 72;
        }

        InitResult result = ConfigInitializer.Run(template, slug, displayName, force);
        if (!result.Success)
        {
            Cli.PrintErrors(result.Errors);
            return 73;
        }

        Console.WriteLine($"已生成候选池 {result.Path}");
        Console.WriteLine("模板只装不变量与词表，元素/ROI/哨兵/loop 由编译期按实际画面生成，全部标 Hypothesis");

        GameConfig? config = ConfigLoader.Load(result.Path).Config;
        bool empty = config is null
            || (config.SemanticTable.Count == 0 && config.Loop.Count == 0);
        Console.WriteLine(empty
            ? "当前候选池为空：先补语义元素与 loop，再跑 --compile-ir 做裁剪与拼接"
            : $"下一步: aga --compile-ir {result.Path} --keep <id,...> --loops <id,...>");
        return 0;
    }

    // 按提名做减法生成第一版IR
    private static int RunCompileIr(CompilePlanOptions plan, bool force)
    {
        string source = ResolveSource(plan.Source);
        if (source.Length == 0)
        {
            Console.Error.WriteLine("找不到源配置，--compile-ir 需给文件路径或游戏标识");
            return 74;
        }

        LoadResult load = ConfigLoader.Load(source);
        if (!load.Success || load.Config is null)
        {
            Cli.PrintErrors(load.Errors);
            return 65;
        }

        IrSelection selection;
        try
        {
            if (plan.PlanPath is not null)
            {
                string planFile = ResolveSource(plan.PlanPath);
                if (planFile.Length == 0)
                {
                    Console.Error.WriteLine($"找不到编译计划: {plan.PlanPath}");
                    return 75;
                }

                selection = IrCompiler.ParsePlan(File.ReadAllText(planFile));
                selection = IrCompiler.EnsureLoopOrder(selection, out bool derivedLoops);
                if (derivedLoops)
                {
                    Console.WriteLine(
                        $"提示：plan 的 loops 为空，已按 add_loops 顺序拼接（{string.Join("→", selection.LoopOrder)}）");
                }
            }
            else
            {
                selection = BuildSelection(plan, load.Config);
            }
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"读取编译计划失败: {e.Message}");
            return 75;
        }
        catch (JsonException e)
        {
            Console.Error.WriteLine($"编译计划 JSON 无效: {e.Message}");
            Console.Error.WriteLine(
                "常见原因：until/guard/expect 必须是断言对象 {op,source,text,negate}，不能写成字符串、空串或裸id");
            return 75;
        }

        if (selection.LoopOrder.Count == 0)
        {
            Console.Error.WriteLine(plan.PlanPath is not null
                ? "编译计划没有给出 loop：loops 要按顺序列出最终执行的 loop id，add_loops 里的新 loop 也要列进去"
                : "源配置没有 loop，无法生成可执行流程：先用 --init 补元素与 loop，或走 --nominate");
            return 75;
        }

        string output = Path.Combine(
            Path.GetDirectoryName(source)!,
            Path.GetFileNameWithoutExtension(source) + ".ir.json");

        CompileResult result = IrCompiler.Compile(load.Config, selection, output, force);
        if (!result.Success)
        {
            Cli.PrintErrors(result.Errors);
            return 76;
        }

        GameConfig config = result.Config!;
        Console.WriteLine($"已编译 {result.Path}");
        Console.WriteLine($"保留元素={config.SemanticTable.Count} 哨兵={config.CoordinateTable.Sentinels.Count} "
            + $"ROI={config.CoordinateTable.Rois.Count} loop={config.Loop.Count}（顺序: {string.Join("→", selection.LoopOrder)}）");
        int noUntil = config.Loop.Count(x => x.Until is null);
        if (noUntil > 0)
        {
            Console.WriteLine(
                $"提示：{noUntil} 个 loop 没有 until（无终态），靠 branch.next 串联与 max_ticks/on_table_miss 兜底");
        }
        Console.WriteLine($"下一步: aga --config {result.Path} --check");
        return 0;
    }

    // 把IR反哺成半通用模板候选，清坐标后供人审再升级golden
    private static int RunRecoverTemplate(
        string source, string? outPath, bool force, string? templateName)
    {
        string configFile = ResolveSource(source);
        if (configFile.Length == 0)
        {
            Console.Error.WriteLine($"找不到IR配置: {source}");
            return 74;
        }

        LoadResult load = ConfigLoader.Load(configFile);
        if (!load.Success || load.Config is null)
        {
            Cli.PrintErrors(load.Errors);
            return 65;
        }

        IReadOnlyList<string> irErrors = ConfigValidator.Validate(load.Config, requireContent: true);
        if (irErrors.Count > 0)
        {
            Cli.PrintErrors(irErrors);
            return 66;
        }

        string template = ConfigInitializer.FindTemplate(AppContext.BaseDirectory, templateName);
        if (template.Length == 0)
        {
            Console.Error.WriteLine(
                $"找不到模板 config/{templateName ?? ConfigInitializer.TemplateName}");
            return 72;
        }

        LoadResult templateLoad = ConfigLoader.Load(template);
        if (!templateLoad.Success || templateLoad.Config is null)
        {
            Cli.PrintErrors(templateLoad.Errors);
            return 65;
        }

        string output = Path.GetFullPath(outPath ?? TemplateRecovery.DefaultPath);
        RecoveryResult result = TemplateRecovery.Recover(
            load.Config, templateLoad.Config, ReadSchemaNotes(template), output, force);
        if (!result.Success)
        {
            Cli.PrintErrors(result.Errors);
            return 76;
        }

        GameConfig recovered = result.Config!;
        Console.WriteLine($"已反哺模板 → {result.Path}");
        Console.WriteLine($"元素={recovered.SemanticTable.Count} loop={recovered.Loop.Count}"
            + $"（顺序: {string.Join("→", recovered.Loop.Select(x => x.Id))}）"
            + $" 清理项={result.Notes.Count}");
        foreach (string note in result.Notes) { Console.WriteLine("  - " + note); }
        Console.WriteLine(
            "半通用档：文字锚点与流程保留，ROI/哨兵/颜色坐标已清空；人审后再合并进 config/template.json");
        return 0;
    }

    // 字段说明属于golden模板，反哺产物沿用原文，避免人审时丢文档
    private static string? ReadSchemaNotes(string templatePath)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(templatePath));
            return document.RootElement.TryGetProperty("_schema_notes", out JsonElement notes)
                ? notes.GetRawText()
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    // 未给CSV的维度默认保留源配置全部，只对显式给出的维度做减法
    // 不给--loops就按源配置现有顺序全部拼接
    internal static IrSelection BuildSelection(CompilePlanOptions plan, GameConfig config)
    {
        IReadOnlyList<string> keep = Split(plan.Keep);
        IReadOnlyList<string> sentinels = Split(plan.Sentinels);
        IReadOnlyList<string> rois = Split(plan.Rois);
        IReadOnlyList<string> loops = Split(plan.Loops);

        return new IrSelection(
            keep.Count > 0 ? keep : config.SemanticTable.Select(x => x.Id).ToArray(),
            sentinels.Count > 0 ? sentinels : config.CoordinateTable.Sentinels.Select(x => x.Id).ToArray(),
            rois.Count > 0 ? rois : config.CoordinateTable.Rois.Select(x => x.Id).ToArray(),
            loops.Count > 0 ? loops : config.Loop.Select(x => x.Id).ToArray());
    }

    // 节流随机源取content_hash前16位十六进制，同配置跨进程得同延迟序列
    private static ulong SeedFrom(string contentHash)
    {
        int colon = contentHash.IndexOf(':');
        ReadOnlySpan<char> hex = colon >= 0 ? contentHash.AsSpan(colon + 1) : contentHash.AsSpan();
        if (hex.Length < 16) { return 1; }

        ulong seed = 0;
        foreach (char c in hex[..16])
        {
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => -1
            };
            if (digit < 0) { return 1; }
            seed = seed * 16 + (ulong)digit;
        }

        return seed;
    }

    private static IReadOnlyList<string> Split(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string ResolveSource(string? value)
    {
        if (string.IsNullOrEmpty(value)) { return ""; }
        if (File.Exists(value)) { return Path.GetFullPath(value); }

        string? configDir = Path.GetDirectoryName(
            ConfigInitializer.FindTemplate(AppContext.BaseDirectory));
        if (configDir is null) { return ""; }

        string named = Path.Combine(configDir, $"game.{value}.json");
        if (File.Exists(named)) { return named; }
        string direct = Path.Combine(configDir, value);
        return File.Exists(direct) ? direct : "";
    }

    // 输出"提示词+配置+屏幕OCR"，整段丢给网页模型产plan
    private static int RunAsk(string? configPath, string? window, string? lang)
    {
        if (string.IsNullOrWhiteSpace(configPath))
        {
            Console.Error.WriteLine("缺少 --config <path>");
            return 64;
        }

        string source = ResolveSource(configPath);
        if (source.Length == 0)
        {
            Console.Error.WriteLine($"找不到配置: {configPath}");
            return 74;
        }

        string json;
        try { json = File.ReadAllText(source); }
        catch (IOException e)
        {
            Console.Error.WriteLine($"读取失败: {e.Message}");
            return 74;
        }

        Console.WriteLine("=== 提示词 ===");
        Console.WriteLine(AuthoringPrompt.Resolve(json));
        Console.WriteLine();
        Console.WriteLine("=== 现有配置 ===");
        Console.WriteLine(json.TrimEnd());
        Console.WriteLine();

        if (!string.IsNullOrWhiteSpace(window))
        {
            (int w, int h, List<OcrLine> lines) = ReadWindowForNomination(window, lang);
            Console.WriteLine("=== 当前屏幕OCR ===");
            if (lines.Count == 0)
            {
                Console.Error.WriteLine("没读到文字：确认窗口未最小化/未被遮挡");
            }
            else
            {
                foreach (OcrLine line in lines)
                {
                    Console.WriteLine($"{line.Text}\tpct={FormatPct(line.Box, w, h)}");
                }
            }

            Console.WriteLine();
        }

        Console.WriteLine("把上面整段复制给网页模型，要求只输出 plan JSON，");
        Console.WriteLine($"存成 build/plan.json 后运行: aga --compile-ir {configPath} --plan build/plan.json");
        return 0;
    }

    private static string FormatPct(OcrBox box, int w, int h) => string.Join(",", box.ToPct(w, h));

    // 每步抓一帧→小模型只答按哪个键/点第几行→攒成IR
    // 模型每步只做一次选择，不碰流程规划，跨屏由人推进游戏
    private static int RunRecord(
        string goal, string window, string? gameId, string? modelDir, int port, string? lang, bool force)
    {
        if (TextInput.IsDirective(goal))
        {
            TextInput.TryResolve(goal, Directory.GetCurrentDirectory(), out string resolved, out string error);
            if (error.Length > 0)
            {
                Console.Error.WriteLine(error);
                return 64;
            }

            goal = TextInput.ToSingleLine(resolved);
        }

        switch (TextInput.Judge(goal))
        {
            case LongTextVerdict.Transcript:
                Console.Error.WriteLine("目标疑似整段终端/日志内容，不是有效目标：请复制目标那句话，或写进txt用 @文件名");
                return 64;
            case LongTextVerdict.Garbled:
                Console.Error.WriteLine("目标里大量问号，像是终端编码坏了：请用 @clip 或把目标存成txt用@文件名");
                return 64;
            case LongTextVerdict.TooLong:
                Console.Error.WriteLine("警告：目标过长，单步决策用不上这么多描述");
                break;
        }

        if (string.IsNullOrWhiteSpace(window))
        {
            Console.Error.WriteLine("--record 需要 --window <标题>：每一步都要抓当前画面");
            return 64;
        }

        if (string.IsNullOrWhiteSpace(gameId))
        {
            Console.Error.WriteLine("--record 需要 --game-id <slug>：录制产物落 config/game.<slug>.ir.json");
            return 64;
        }

        string template = ConfigInitializer.FindTemplate(AppContext.BaseDirectory);
        if (template.Length == 0)
        {
            Console.Error.WriteLine("找不到 config/template.json");
            return 70;
        }

        LoadResult load = ConfigLoader.Load(template);
        if (!load.Success || load.Config is null)
        {
            Cli.PrintErrors(load.Errors);
            return 65;
        }

        List<string> verbs = [.. load.Config.Action.Verbs.Select(x => x.Id)];
        if (verbs.Count == 0)
        {
            Console.Error.WriteLine("模板里没有动作集，模型无从选择");
            return 70;
        }

        string dir = modelDir ?? "models";
        string modelPath = Path.GetFullPath(Path.Combine(dir, "qwen3-0.6b-q4_k_m.gguf"));
        if (!File.Exists(modelPath))
        {
            Console.Error.WriteLine($"模型文件不存在: {modelPath}");
            return 70;
        }

        // grammar随每次请求下发（行号按本帧枚举），服务端不需要grammar文件
        ModelServerSpec spec = ModelServerSpec.ForLlamaServer(
            port, modelPath, maxTokens: StepClient.MaxTokens,
            exePath: LlamaServerLocator.Resolve(), contextSize: 2048, gpuLayers: 0);

        List<RecordedStep> steps = [];
        try
        {
            using var server = LocalModelServer.Spawn(spec);
            Cli.PrintStage(1, $"model    ready={server.IsReady} exe={Path.GetFileName(spec.ExePath)}");
            var client = new StepClient(server);

            while (true)
            {
                (int w, int h, List<OcrLine> lines) = ReadWindowForNomination(window, lang);
                if (lines.Count == 0)
                {
                    Console.Error.WriteLine("画面没读到文字：确认窗口未最小化/未被遮挡");
                    if (!AskContinue("回车重抓, q结束")) { break; }
                    continue;
                }

                Console.WriteLine($"当前画面 {lines.Count} 行:");
                for (int i = 0; i < lines.Count; i++)
                {
                    Console.WriteLine($"  {i + 1}. {lines[i].Text}\tpct={FormatPct(lines[i].Box, w, h)}");
                }

                StepResult? result = null;
                for (int attempt = 0; attempt < 3 && result?.Choice is null; attempt++)
                {
                    result = client.Ask(
                        goal,
                        [.. lines.Select(x => TextNormalizer.CollapseCjkSpaces(x.Text))],
                        verbs);
                    if (result.Choice is null)
                    {
                        Console.Error.WriteLine($"模型没给出可用动作: {result.Error}");
                    }
                }

                if (result?.Choice is null)
                {
                    if (!AskContinue("回车重问, q结束")) { break; }
                    continue;
                }

                StepChoice choice = result.Choice;
                OcrLine? hit = choice.AnchorText.Length == 0
                    ? null
                    : lines.FirstOrDefault(
                        l => TextNormalizer.CollapseCjkSpaces(l.Text).Trim() == choice.AnchorText);
                string label = hit?.Text ?? "只按键不点";
                Console.WriteLine($"模型建议: {choice.Verb} → {label}");

                InteractiveShell.FlushInput();
                Console.Write("回车接受, r重问, s结束录制, e跳过这步: ");
                string action = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
                if (action is "s" or "quit") { break; }
                if (action is "e" or "r") { continue; }

                if (hit is not null)
                {
                    OcrLine hitLine = hit.Value;
                    steps.Add(new RecordedStep(choice.Verb, choice.AnchorText, hitLine.Text, PctOf(hitLine.Box, w, h)));
                }
                else
                {
                    steps.Add(new RecordedStep(choice.Verb, "", "", []));
                }

                Console.WriteLine($"已录 {steps.Count} 步：把游戏推进到下一屏后回车");
                InteractiveShell.FlushInput();
                if (Console.ReadLine() is null) { break; }
            }
        }
        catch (Exception e) when (e is ModelServerException or IOException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"模型server启动失败: {e.Message}");
            Console.Error.WriteLine("安装: winget install ggml.llamacpp,或用 --model-dir 指定模型目录");
            return 71;
        }

        if (steps.Count == 0)
        {
            Console.Error.WriteLine("没录到任何步骤，未产出IR");
            return 75;
        }

        Console.WriteLine($"录制完成 {steps.Count} 步:");
        for (int i = 0; i < steps.Count; i++)
        {
            RecordedStep step = steps[i];
            Console.WriteLine($"  {i + 1}. {step.Verb} → {(step.AnchorText.Length > 0 ? step.Label : "只按键")}");
        }

        return BuildFirstIr(gameId, StepRecorder.BuildPlan(steps), force);
    }

    private static bool AskContinue(string prompt)
    {
        InteractiveShell.FlushInput();
        Console.Write(prompt + ": ");
        string answer = (Console.ReadLine() ?? "q").Trim().ToLowerInvariant();
        return answer is not ("q" or "quit");
    }

    private static double[] PctOf(OcrBox box, int w, int h) => box.ToPct(w, h);

    // 一句目标→模型薄提名→OCR补坐标→plan，模型用完即杀
    // 给--config时把plan保守并入该配置，产物落.ir.json
    private static int RunNominate(
        string goal, string? gameId, string? modelDir, int port, string? window, string? lang,
        string? baseConfig, bool force)
    {
        if (TextInput.IsDirective(goal))
        {
            TextInput.TryResolve(goal, Directory.GetCurrentDirectory(), out string resolved, out string error);
            if (error.Length > 0)
            {
                Console.Error.WriteLine(error);
                return 64;
            }

            goal = TextInput.ToSingleLine(resolved);
        }

        switch (TextInput.Judge(goal))
        {
            case LongTextVerdict.Transcript:
                Console.Error.WriteLine("目标疑似终端回放，不是有效目标：请复制目标那句话，或写进txt用 @文件名");
                return 64;
            case LongTextVerdict.Garbled:
                Console.Error.WriteLine("目标里大量问号，像是终端编码坏了：请用 @clip 或写进txt用 @文件名");
                return 64;
            case LongTextVerdict.TooLong:
                Console.Error.WriteLine("警告：目标过长，模型很难匹配到画面锚点");
                break;
        }

        if (string.IsNullOrWhiteSpace(window))
        {
            Console.Error.WriteLine("提示：未指定 --nominate-window，抓不到画面文字，锚点会全部进 Unresolved");
        }

        string dir = modelDir ?? "models";
        string modelPath = Path.GetFullPath(Path.Combine(dir, "qwen3-0.6b-q4_k_m.gguf"));
        string grammar = Path.GetFullPath(Path.Combine(dir, "action.gbnf"));
        if (!File.Exists(modelPath))
        {
            Console.Error.WriteLine($"模型文件不存在: {modelPath}");
            return 70;
        }
        if (!File.Exists(grammar))
        {
            Console.Error.WriteLine($"GBNF不存在: {grammar}");
            return 70;
        }

        List<string> screenTexts = [];
        List<OcrLine> ocrLines = [];
        int frameW = 0;
        int frameH = 0;
        if (!string.IsNullOrWhiteSpace(window))
        {
            (frameW, frameH, ocrLines) = ReadWindowForNomination(window, lang);
            foreach (OcrLine line in ocrLines) { screenTexts.Add(line.Text); }
        }

        ModelServerSpec spec = ModelServerSpec.ForLlamaServer(
            port, modelPath, maxTokens: 512, grammar: grammar,
            exePath: LlamaServerLocator.Resolve(), contextSize: 2048, gpuLayers: 0);

        NominationResult result;
        try
        {
            using var server = LocalModelServer.Spawn(spec);
            Cli.PrintStage(1, $"model    ready={server.IsReady} exe={Path.GetFileName(spec.ExePath)}");
            var client = new NominationClient(server);
            result = client.NominateAsync(goal, gameId ?? "", screenTexts).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is ModelServerException or IOException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"模型server启动失败: {e.Message}");
            Console.Error.WriteLine("安装: winget install ggml.llamacpp,或用 --model-dir 指定模型目录");
            return 71;
        }

        if (result.Draft is null)
        {
            Console.Error.WriteLine($"薄提名失败: {result.Error}");
            // 压缩连续空白，避免模型退化出的成片换行淹没终端
            string raw = string.Join(' ',
                result.RawText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            Console.Error.WriteLine($"原始输出({result.RawText.Length}字符): {(raw.Length > 600 ? raw[..600] + "..." : raw)}");
            return 72;
        }

        NominationTranslation translation = NominationTranslator.Translate(
            result.Draft, ocrLines, frameW, frameH);
        if (translation.Plan.AddElements.Count == 0)
        {
            Console.Error.WriteLine(ocrLines.Count == 0
                ? "画面没有读到任何文字：确认窗口未最小化/未被遮挡，或换 --nominate-window"
                : $"画面读到 {ocrLines.Count} 行文字，但提名锚点都没匹配上：目标里的词可能不在当前画面");
        }

        string planJson = JsonSerializer.Serialize(translation.Plan, AgaJsonContext.Default.CompilePlan);

        Console.WriteLine("薄提名与翻译结果:");
        Console.WriteLine($"  goal         {result.Draft.Goal}");
        Console.WriteLine($"  game_id      {result.Draft.GameId}");
        Console.WriteLine($"  steps        {result.Draft.Steps.Count}");
        Console.WriteLine($"  add_rois     {translation.Plan.AddRois.Count}");
        Console.WriteLine($"  add_elements {translation.Plan.AddElements.Count}");
        Console.WriteLine($"  add_loops    {translation.Plan.AddLoops.Count}");
        Console.WriteLine($"  unresolved   {translation.Unresolved.Count}");
        Console.WriteLine("plan:");
        Console.WriteLine(planJson);
        if (translation.Unresolved.Count > 0)
        {
            Console.WriteLine("unresolved(画面上没匹配到,需打回重提或真跑验):");
            foreach (UnresolvedAnchor u in translation.Unresolved)
            {
                Console.WriteLine($"  {u.Order}. {u.Name} [{u.Confidence}] {u.AnchorText}");
            }
        }

        if (!string.IsNullOrWhiteSpace(baseConfig))
        {
            return MergeIntoBase(baseConfig, translation.Plan, force);
        }

        // 提名是静态的（只读一帧，不点游戏），有游戏标识就直接落首版IR
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            return BuildFirstIr(gameId, translation.Plan, force);
        }

        return 0;
    }

    // 以template.json为骨架，把提名产物直接编译成首版IR，全部Hypothesis待真跑验证
    private static int BuildFirstIr(string slug, CompilePlan plan, bool force)
    {
        if (!ConfigInitializer.IsValidSlug(slug))
        {
            Console.Error.WriteLine("游戏标识只允许小写字母、数字、下划线、连字符，且不能以连字符开头");
            return 73;
        }

        if (plan.AddElements.Count == 0 && plan.AddLoops.Count == 0)
        {
            Console.Error.WriteLine("没有命中任何锚点，无法产出首版IR：给 --nominate-window 抓一帧OCR，或用 --config 并入已有配置");
            return 75;
        }

        string template = ConfigInitializer.FindTemplate(AppContext.BaseDirectory);
        if (template.Length == 0)
        {
            Console.Error.WriteLine("找不到 config/template.json");
            return 70;
        }

        LoadResult load = ConfigLoader.Load(template);
        if (!load.Success || load.Config is null)
        {
            Cli.PrintErrors(load.Errors);
            return 65;
        }

        GameConfig config = load.Config;
        ApplyGameMeta(config, slug);
        CompilePlan merged = PlanMerger.Merge(plan, config);
        string output = Path.Combine(Path.GetDirectoryName(template)!, $"game.{slug}.ir.json");
        CompileResult result = IrCompiler.Compile(config, IrCompiler.FromPlan(merged), output, force);
        if (!result.Success)
        {
            Cli.PrintErrors(result.Errors);
            return 76;
        }

        GameConfig ir = result.Config!;
        Console.WriteLine($"已生成首版IR → {result.Path}");
        Console.WriteLine($"元素={ir.SemanticTable.Count} 哨兵={ir.CoordinateTable.Sentinels.Count} "
            + $"ROI={ir.CoordinateTable.Rois.Count} loop={ir.Loop.Count}（顺序: {string.Join("→", merged.Loops)}）");
        Console.WriteLine("全部为Hypothesis，需 --window 真跑并 replay match 才晋升");
        return 0;
    }

    internal static void ApplyGameMeta(GameConfig config, string slug)
    {
        string gameId = $"urn:autogame:game:{slug}";
        config.Meta.GameId = gameId;
        config.Meta.GameName = slug;
        config.Meta.Namespace = ["urn:autogame:generic", gameId];
    }

    // 已有元素/loop全保留，新项避让重名，锚点相同的复用已有元素
    private static int MergeIntoBase(string baseConfig, CompilePlan plan, bool force)
    {
        string baseFile = ResolveSource(baseConfig);
        if (baseFile.Length == 0)
        {
            Console.Error.WriteLine($"找不到基线配置: {baseConfig}");
            return 74;
        }

        LoadResult load = ConfigLoader.Load(baseFile);
        if (!load.Success || load.Config is null)
        {
            Cli.PrintErrors(load.Errors);
            return 65;
        }

        PlanMerger.DropReplacedLoops(load.Config, plan);
        CompilePlan merged = PlanMerger.Merge(plan, load.Config);
        if (merged.Loops.Count == 0)
        {
            Console.Error.WriteLine("本次没有命中任何锚点（未给 --nominate-window 或画面不含锚点文字），基线也没有可用 loop，无法生成IR");
            Console.Error.WriteLine("请给 --nominate-window 指定游戏窗口抓一帧OCR，或改用已有元素/loop的配置作基线");
            return 75;
        }

        CompileResult result = IrCompiler.Compile(
            load.Config, IrCompiler.FromPlan(merged), IrOutputPath(baseFile), force);
        if (!result.Success)
        {
            Cli.PrintErrors(result.Errors);
            return 76;
        }

        GameConfig config = result.Config!;
        Console.WriteLine($"已并入基线配置 → {result.Path}");
        Console.WriteLine($"元素={config.SemanticTable.Count} 哨兵={config.CoordinateTable.Sentinels.Count} "
            + $"ROI={config.CoordinateTable.Rois.Count} loop={config.Loop.Count}（顺序: {string.Join("→", merged.Loops)}）");
        return 0;
    }

    private static string IrOutputPath(string source)
    {
        string name = Path.GetFileName(source);
        if (name.EndsWith(".ir.json", StringComparison.OrdinalIgnoreCase)) { return source; }
        return Path.Combine(
            Path.GetDirectoryName(source)!, Path.GetFileNameWithoutExtension(name) + ".ir.json");
    }

    // 抓一帧OCR供提名补坐标，失败返回空表让上层走Unresolved
    private static (int W, int H, List<OcrLine> Lines) ReadWindowForNomination(string title, string? lang)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero) { return (0, 0, []); }

        using var capture = new WgcCaptureBackend(hwnd);
        var ocr = OcrSourceFactory.Create();
        if (!capture.Available || !ocr.Available) { return (0, 0, []); }

        RoiFrame frame = default;
        for (int i = 0; i < 50; i++)
        {
            Thread.Sleep(20);
            frame = capture.ReadRoi("screen", i);
            if (frame.Bgra.Length > 0) { break; }
        }

        if (frame.Bgra.Length == 0) { return (0, 0, []); }
        List<OcrLine> lines = [.. ocr.Read(frame, new OcrReadSpec(lang, 0, 0, 0, 0))];
        return (frame.Width, frame.Height, lines);
    }

    private static int RunPlan(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            Console.Error.WriteLine("缺少 plan 文件: run-plan <plan.json>");
            return 64;
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"读取 plan 失败: {e.Message}");
            return 66;
        }

        bool pageActions;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            pageActions = document.RootElement.TryGetProperty("pages", out _);
        }
        catch (JsonException e)
        {
            Console.Error.WriteLine($"plan JSON 无法解析: {e.Message}");
            return 65;
        }

        if (pageActions)
        {
            PageActionCompileResult compiled = PageActionCompiler.Compile(json);
            if (!compiled.Success || compiled.Plan is null)
            {
                Console.Error.WriteLine(compiled.Errors.FirstOrDefault() ?? "page-action plan 编译失败");
                return 65;
            }
            PageActionResult outcome = new PageActionExecutor().Run(compiled.Plan);
            Console.WriteLine(McpServer.PageActionJson(outcome));
            return outcome.Success ? 0 : 69;
        }

        Console.Error.WriteLine("plan 缺少 pages，通用页面动作协议必须包含 pages");
        return 65;
    }

    // 抓指定窗口一帧并做OCR，输出文本行与包围盒
    private static int RunRead(string title, string? lang, string? roi, string? snapshot)
    {
        int roiX = 0, roiY = 0, roiW = 0, roiH = 0;
        if (!string.IsNullOrWhiteSpace(roi))
        {
            string[] parts = roi.Split(',');
            if (parts.Length != 4 || !int.TryParse(parts[0], out roiX) || !int.TryParse(parts[1], out roiY)
                || !int.TryParse(parts[2], out roiW) || !int.TryParse(parts[3], out roiH))
            {
                Console.Error.WriteLine("--roi 需为 x,y,w,h 四个整数");
                return 64;
            }
        }

        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero)
        {
            Console.Error.WriteLine($"未找到可见窗口(标题含 '{title}')");
            return 67;
        }

        using var capture = new WgcCaptureBackend(hwnd);
        if (!capture.Available)
        {
            Console.Error.WriteLine("wgc_capture 不可用：wgc_capture.dll 未编译/未放置，或窗口无法捕获");
            return 68;
        }

        var ocr = OcrSourceFactory.Create();
        if (!ocr.Available)
        {
            Console.Error.WriteLine("OCR 引擎不可用");
            return 71;
        }

        // WGC经专用线程异步投递，轮询等首帧
        RoiFrame frame = default;
        for (int i = 0; i < 50; i++)
        {
            Thread.Sleep(20);
            frame = capture.ReadRoi("screen", i);
            if (frame.Bgra.Length > 0) { break; }
        }

        if (frame.Bgra.Length == 0)
        {
            Console.Error.WriteLine("未取到帧");
            return 69;
        }

        Cli.PrintStage(1, $"capture   {frame.Width}×{frame.Height} stride={frame.Stride} {frame.Bgra.Length} bytes");
        if (snapshot is not null)
        {
            try
            {
                FrameImage.SaveBmp(snapshot, frame);
                Cli.PrintStage(1, $"snapshot  {snapshot}");
            }
            catch (Exception e) when (e is IOException or ArgumentException)
            {
                Console.Error.WriteLine($"截图失败: {e.Message}");
                return 70;
            }
        }

        string roiLabel = roiW > 0 ? $"{roiX},{roiY},{roiW},{roiH}" : "整帧";
        Cli.PrintStage(2, $"ocr       engine={ocr.Id} lang={lang ?? "默认"} roi={roiLabel}");
        long start = Environment.TickCount64;
        IReadOnlyList<OcrBox> boxes = [.. ocr.Read(frame, new OcrReadSpec(lang, roiX, roiY, roiW, roiH)).Select(x => x.Box)];
        double ms = Environment.TickCount64 - start;
        Cli.PrintStage(3, $"ocr       {boxes.Count} 行 耗时={ms}ms");
        Cli.PrintReading(title, boxes, frame.Width, frame.Height);
        return 0;
    }

    // 每帧OCR成元素表，输出一行确定性JSON
    private static int RunObserve(
        string title, string? configPath, string? lang, int ticks,
        string? outPath, string? snapshot, bool onlyChanged)
    {
        if (string.IsNullOrWhiteSpace(configPath))
        {
            Console.Error.WriteLine("--observe 需要 --config <ir.json>");
            return 64;
        }

        LoadResult load = ConfigLoader.Load(configPath);
        if (!load.Success || load.Config is null)
        {
            Cli.PrintErrors(load.Errors);
            return 65;
        }

        IReadOnlyList<string> configErrors = ConfigValidator.Validate(load.Config, requireContent: true);
        if (configErrors.Count > 0)
        {
            Cli.PrintErrors(configErrors);
            return 66;
        }

        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero)
        {
            Console.Error.WriteLine($"未找到可见窗口(标题含 '{title}')");
            return 67;
        }

        using var capture = new WgcCaptureBackend(hwnd);
        if (!capture.Available)
        {
            Console.Error.WriteLine("wgc_capture 不可用：wgc_capture.dll 未编译/未放置，或窗口无法捕获");
            return 68;
        }

        var ocr = OcrSourceFactory.Create(load.Config);
        if (!ocr.Available)
        {
            Console.Error.WriteLine("OCR 引擎不可用");
            return 71;
        }

        RoiFrame first = default;
        for (int i = 0; i < 50; i++)
        {
            Thread.Sleep(20);
            first = capture.ReadRoi("screen", i);
            if (first.Bgra.Length > 0) { break; }
        }

        if (first.Bgra.Length == 0)
        {
            Console.Error.WriteLine("未取到帧");
            return 69;
        }

        if (snapshot is not null)
        {
            try
            {
                FrameImage.SaveBmp(snapshot, first);
                Console.WriteLine($"snapshot  {snapshot}");
            }
            catch (Exception e) when (e is IOException or ArgumentException)
            {
                Console.Error.WriteLine($"截图失败: {e.Message}");
                return 70;
            }
        }

        ObservationCompiler compiler = new(load.Config, first.Width, first.Height);
        HsvPixelSentinel pixel = new();
        Console.WriteLine(
            $"观测 {title}  {first.Width}×{first.Height}  ticks={ticks}  "
            + $"元素表={load.Config.SemanticTable.Count} ROI={load.Config.CoordinateTable.Rois.Count} "
            + $"哨兵={load.Config.CoordinateTable.Sentinels.Count}");

        StreamWriter writer = OpenObserveSink(outPath);
        int frames = 0;
        int elements = 0;
        int changes = 0;
        long start = Environment.TickCount64;
        IReadOnlyList<ObservedElement>? previous = null;
        string? previousDigest = null;
        try
        {
            for (int tick = 0; tick < ticks; tick++)
            {
                RoiFrame frame = tick == 0 ? first : capture.ReadRoi("screen", tick);
                if (frame.Bgra.Length == 0) { continue; }

                ObservationEvidence evidence = new(
                    ElementFrameSource.ReadRois(ocr, frame, load.Config, lang),
                    ElementFrameSource.ReadSentinels(pixel, frame, load.Config),
                    new HashSet<string>(StringComparer.Ordinal) { "capture_ok" });
                ObservationFrame observed = compiler.Compile(evidence);

                ObservationDelta delta = previous is null
                    ? ObservationDelta.Empty
                    : ObservationDiff.Compare(previous, observed.Elements);
                bool changed = previousDigest is null
                    || !previousDigest.Equals(observed.Digest, StringComparison.Ordinal);

                WriteObservedFrame(
                    writer, tick, frame.Width, frame.Height, observed, delta, changed, onlyChanged);

                previous = observed.Elements;
                previousDigest = observed.Digest;
                frames++;
                elements += observed.Elements.Count;
                if (changed) { changes++; }
            }
        }
        finally
        {
            writer.Flush();
            if (outPath is not null) { writer.Dispose(); }
        }

        Console.WriteLine(outPath is null
            ? $"帧={frames} 元素={elements} 均={elements / Math.Max(1, frames)} 变化={changes} 耗时={Environment.TickCount64 - start}ms"
            : $"已写出 {outPath}，帧={frames} 元素={elements} 变化={changes} 耗时={Environment.TickCount64 - start}ms");
        return frames > 0 ? 0 : 69;
    }

    private static StreamWriter OpenObserveSink(string? outPath)
    {
        Stream sink = outPath is null ? Console.OpenStandardOutput() : File.Create(outPath);
        return new StreamWriter(sink, new UTF8Encoding(false), 4096, leaveOpen: outPath is null)
        {
            AutoFlush = false,
            NewLine = "\n"
        };
    }

    // 窗口找不到，DLL不可用，取不到帧都在这里挡住，返回文案而不是抛
    private static (IFrameSource? Source, WgcCaptureBackend? Capture, IntPtr Target, string? Error) BuildLiveSource(
        string title, GameConfig config, string? lang)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero)
        {
            return (null, null, IntPtr.Zero, $"未找到可见窗口(标题含 '{title}')");
        }

        WgcCaptureBackend capture = new(hwnd);
        if (!capture.Available)
        {
            capture.Dispose();
            return (null, null, IntPtr.Zero, "wgc_capture 不可用：wgc_capture.dll 未编译/未放置，或窗口无法捕获");
        }

        bool simd = config.CoordinateTable.Ocr.Engine == "simd";
        // WinOCR走native帧仓，Simd需要C#读取BGRA后本地推理
        if (!WgcNative.HasExport("wgc_frame_meta") || !WgcNative.HasExport("wgc_probe")
            || (!simd && !WgcNative.HasExport("wgc_ocr_session")))
        {
            capture.Dispose();
            return (null, null, IntPtr.Zero, "wgc_capture.dll 缺少所需下沉导出，请重编native");
        }

        // 等首帧的元信息，只取宽高不搬像素
        int width = 0, height = 0, stride = 0;
        ulong timestamp = 0;
        for (int i = 0; i < 50; i++)
        {
            Thread.Sleep(20);
            if (capture.TryGetMeta(out width, out height, out stride, out timestamp) && width > 0 && height > 0)
            {
                break;
            }
        }

        if (width <= 0 || height <= 0)
        {
            capture.Dispose();
            return (null, null, IntPtr.Zero, "未取到帧");
        }

        SessionPixelSentinel sessionPixel = new(capture.Session);
        IFrameSource source = simd
            ? new ElementFrameSource(config, capture, OcrSourceFactory.Create(config), sessionPixel, width, height, lang)
            : new NativeSessionFrameSource(
                config, capture, new SessionOcrSource(capture.Session), sessionPixel, width, height, lang);
        return (source, capture, hwnd, null);
    }

    // 保证AOT安全，且中文不转成转义序列
    private static void WriteObservedFrame(
        StreamWriter writer, int tick, int width, int height, ObservationFrame frame,
        ObservationDelta delta, bool changed, bool compact)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter json = new(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }))
        {
            json.WriteStartObject();
            json.WriteNumber("tick", tick);
            json.WriteBoolean("changed", changed);
            json.WriteString("digest", frame.Digest);

            // 紧凑模式只吐变化信号，帧内容省略，便于长时间跑观测
            if (compact && !changed)
            {
                json.WriteEndObject();
            }
            else
            {
                json.WriteNumber("width", width);
                json.WriteNumber("height", height);
                WriteDelta(json, delta);

                json.WriteStartArray("elements");
                foreach (ObservedElement element in frame.Elements)
                {
                    json.WriteStartObject();
                    json.WriteString("id", element.Id);
                    json.WriteString("kind", element.Kind.ToString());
                    json.WriteString("text", element.Text);
                    json.WriteStartArray("box");
                    json.WriteNumberValue(element.Box.X);
                    json.WriteNumberValue(element.Box.Y);
                    json.WriteNumberValue(element.Box.W);
                    json.WriteNumberValue(element.Box.H);
                    json.WriteEndArray();
                    json.WriteString("roi", element.RoiId);
                    json.WriteString("group", element.GroupId);
                    json.WriteString("state", element.State.ToString());
                    json.WriteString("evidence", element.Evidence);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }
        }

        writer.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    private static void WriteDelta(Utf8JsonWriter json, ObservationDelta delta)
    {
        json.WriteStartObject("delta");
        WriteStringArray(json, "appeared", delta.Appeared);
        WriteStringArray(json, "disappeared", delta.Disappeared);
        WriteStringArray(json, "moved", delta.Moved);
        WriteStringArray(json, "text_changed", delta.TextChanged);
        json.WriteEndObject();
    }

    private static void WriteStringArray(Utf8JsonWriter json, string name, IReadOnlyList<string> values)
    {
        json.WriteStartArray(name);
        foreach (string value in values)
        {
            json.WriteStringValue(value);
        }

        json.WriteEndArray();
    }

    // 抓取指定窗口N帧，dump每帧RoiFrame尺寸/均值亮度，并测实际FPS
    // 验证所谓的60fps锁/HDR/混合显卡在本机的表现
    private static int RunCaptureSmoke(string title, int ticks)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        if (hwnd == IntPtr.Zero)
        {
            Console.Error.WriteLine($"未找到可见窗口(标题含 '{title}')");
            return 67;
        }

        using var capture = new WgcCaptureBackend(hwnd);
        if (!capture.Available)
        {
            Console.Error.WriteLine("wgc_capture 不可用：wgc_capture.dll 未编译/未放置，或窗口无法捕获");
            return 68;
        }

        Cli.PrintStage(1, $"capture   hwnd={hwnd} 开始抓取 {ticks} 帧");
        long start = Environment.TickCount64;
        int framesRead = 0;
        for (int i = 0; i < ticks; i++)
        {
            Thread.Sleep(20); // 读端限速≈50Hz，投递节奏由FrameArrived决定
            RoiFrame frame = capture.ReadRoi("c3", i);
            if (frame.Bgra.Length == 0)
            {
                Cli.PrintStage(2 + i, $"frame {i}: 无新帧");
                continue;
            }

            framesRead++;
            ReadOnlySpan<byte> px = frame.Bgra.Span;
            ulong sum = 0;
            int step = Math.Max(4, px.Length / 4000) & ~3; // 抽样上限约4000点，步长按4字节对齐使px[j]恒为B通道
            int samples = 0;
            for (int j = 0; j < px.Length; j += step)
            {
                sum += px[j]; // 采样B通道估亮度
                samples++;
            }
            double mean = samples == 0 ? 0 : (double)sum / samples;
            Cli.PrintStage(2 + i, $"frame {i}: {frame.Bgra.Length} bytes, 均值亮度≈{mean:F1}");
        }

        double elapsed = (Environment.TickCount64 - start) / 1000.0;
        double fps = framesRead / Math.Max(elapsed, 1e-3);
        ulong delivered = capture.DeliveredFrames;
        double realFps = delivered / Math.Max(elapsed, 1e-3);
        Cli.PrintStage(99, $"capture   读到的帧={framesRead} 真实投递={delivered} 用时={elapsed:F2}s 读取≈{fps:F1}FPS 实际≈{realFps:F1}FPS");
        return 0;
    }
}
