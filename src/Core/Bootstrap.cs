using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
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

        if (options.Compile is not null)
        {
            return RunCompileIr(options.Compile, options.Force);
        }

        if (options.PickPath is not null)
        {
            return RunPick(options.PickPath, options.PickAt, options.PickRadius);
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
        // 记录层在内、节流层在外，回放校验用内层的真实动作序列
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

    // 从模板生成候选池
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
            return 75;
        }

        if (selection.LoopOrder.Count == 0)
        {
            Console.Error.WriteLine("源配置没有 loop，无法生成可执行流程：先用 --init 补元素与 loop，或走 --nominate");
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
        Console.WriteLine($"下一步: aga --config {result.Path} --check");
        return 0;
    }

    // 未给CSV的维度默认保留源配置全部，只对显式给出的维度做减法
    // loop同理：不给--loops就按源配置现有顺序全部拼接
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

    // 一句目标→模型薄提名→OCR补坐标→plan，模型用完即杀
    // 给--config时把plan保守并入该配置，产物落 .ir.json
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

        return 0;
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

        CompilePlan merged = PlanMerger.Merge(plan, load.Config);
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
        var ocr = new RealOcrSource();
        if (!capture.Available || !ocr.Available) { return (0, 0, []); }

        RoiFrame frame = default;
        for (int i = 0; i < 50; i++)
        {
            Thread.Sleep(20);
            frame = capture.ReadRoi("screen", i);
            if (frame.Bgra.Length > 0) { break; }
        }

        if (frame.Bgra.Length == 0) { return (0, 0, []); }
        List<OcrBox> boxes = [.. ocr.ReadBoxes(frame, new OcrReadSpec(lang, 0, 0, 0, 0))];
        return (frame.Width, frame.Height, [.. RealOcrSource.ToLines("screen", boxes)]);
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

        var ocr = new RealOcrSource();
        if (!ocr.Available)
        {
            Console.Error.WriteLine("wgc_ocr 导出不可用：wgc_capture.dll 未更新");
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
        Cli.PrintStage(2, $"ocr       lang={lang ?? "系统默认"} roi={roiLabel}");
        long start = Environment.TickCount64;
        IReadOnlyList<OcrBox> boxes = ocr.ReadBoxes(frame, new OcrReadSpec(lang, roiX, roiY, roiW, roiH));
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

        var ocr = new RealOcrSource();
        if (!ocr.Available)
        {
            Console.Error.WriteLine("wgc_ocr 导出不可用：wgc_capture.dll 未更新");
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

    // 窗口找不到、DLL不可用、取不到帧都在这里挡住，返回文案而不是抛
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

        //OCR/哨兵都在DLL里读帧
        // --read/--observe仍各自构造RealOcrSource读整帧
        if (!WgcNative.HasExport("wgc_frame_meta") || !WgcNative.HasExport("wgc_ocr_session")
            || !WgcNative.HasExport("wgc_probe"))
        {
            capture.Dispose();
            return (null, null, IntPtr.Zero, "wgc_capture.dll 缺少下沉导出(frame_meta/ocr_session/probe)，请重编native");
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

        SessionOcrSource sessionOcr = new(capture.Session);
        SessionPixelSentinel sessionPixel = new(capture.Session);
        return (
            new NativeSessionFrameSource(
                config, capture, sessionOcr, sessionPixel, width, height, lang),
            capture,
            hwnd,
            null);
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
