using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core;

// --compile-ir的保留清单，--plan与四个CSV互斥，给了plan就忽略CSV
public sealed record CompilePlanOptions(
    string? Source,
    string? PlanPath,
    string? Keep,
    string? Sentinels,
    string? Rois,
    string? Loops);

public sealed record CliOptions(
    string? ConfigPath,
    bool ShowList,
    bool CheckOnly,
    bool ShowHelp,
    string? NormalPath,
    string? BuildDir,
    string? TracePath,
    int Ticks,
    bool ShowDeps,
    string? CaptureWindow,
    bool ListWindows,
    string? ReadWindow,
    string? Lang,
    string? Roi,
    string? ObserveWindow,
    string? OutPath,
    string? SnapshotPath,
    bool OnlyChanged,
    string? InitGame,
    string? GameName,
    bool Force,
    string? Template,
    CompilePlanOptions? Compile)
{
    // --record observe-only录制：窗口标题与输出目录
    public string? RecordWindow { get; init; }
    public int RecordIntervalMs { get; init; } = 33;

    // --window让--ticks走窗口而不是合成帧
    public string? EpisodeWindow { get; init; }

    // --check-plan只做plan编译校验，不执行
    public string? CheckPlanPath { get; init; }

    // --patch-plan按补丁改单步，配合--patch-file，全局段禁改
    public string? PatchPlanPath { get; init; }
    public string? PatchFilePath { get; init; }

    // --reflect循环监督走位:只读小地图报停滞/偏航/到达，不接管方向
    public string? ReflectPlanPath { get; init; }

    // 编译产物全Hypothesis时用它跑
    public string? LoopId { get; init; }

    // 真发键走SendInput，默认只记录
    public bool Arm { get; init; }

    // 离线BMP跑OCR，输出结构化JSON，不抓窗口
    public string? ReadFilePath { get; init; }

    // 从截图采样颜色生成哨兵区间
    public string? PickPath { get; init; }

    // 采样点像素坐标x,y，不给则采样整帧
    public string? PickAt { get; init; }

    public int PickRadius { get; init; } = 20;

    // 用BMP截图跑小地图空间读数，不需要窗口
    public string? SpatialFramePath { get; init; }

    // 直接抓窗口跑小地图空间读数
    public string? SpatialWindowTitle { get; init; }

    public double SpatialGain { get; init; } = 0.10;

    public double SpatialTol { get; init; } = 12;

    // -i交互式问答，默认关闭保持命令行可复现
    // 输出提示词+配置+屏幕OCR，供整段丢给网页模型
    public bool AskPrompt { get; init; }

    // stdio上跑MCP，暴露observe/click/press确定性能力给外部harness
    public bool Mcp { get; init; }

    // IR反哺半通用模板，留文字清坐标，产物默认落build/template.generated.json
    public string? RecoverTemplate { get; init; }

    // run-plan子命令的JSON文件路径
    public string? RunPlanPath { get; init; }

    // 从指定步骤续跑，不给序号则为start_steps:0或loop.steps:0
    public string? GoOn { get; init; }

    // 后台监管任务入口，由aga_job_start生成命令后调用
    public string? SupervisePlanPath { get; init; }
    public string? JobDir { get; init; }

    // run-plan断点续跑:写断点到CheckpointPath,从ResumeFrom读取并校验后恢复
    public string? CheckpointPath { get; init; }
    public string? ResumeFrom { get; init; }

    // critic自纠错:失败现场包路径(执行器写),supervisor按需透传给子进程
    public string? CriticRequestPath { get; init; }
    // --apply-critic应用单步补丁并重锚断点;--restore-critic回滚到补丁前副本
    public string? ApplyCriticPlanPath { get; init; }
    public string? RestoreCriticPlanPath { get; init; }
    // --critic开启supervisor的needs_critic语义,--critic-max-attempts为预算上限
    public bool CriticMode { get; init; }
    public int? CriticMaxAttempts { get; init; }

    // 孤儿job清扫目录，空串=默认job根
    public string? SweepJobsPath { get; init; }

    // 长跑控制:累计完成条目上限与截止时间，二者给定时重复起plan直到满足
    public int? MaxItems { get; init; }
    public string? Until { get; init; }
}

// Parse分派与交互菜单共用，改名只改这里
public static class CliFlags
{
    public const string Config = "--config";
    public const string Normal = "--normal";
    public const string Compile = "--compile";
    public const string Trace = "--trace";
    public const string Ticks = "--ticks";
    public const string List = "--list";
    public const string Deps = "--deps";
    public const string Capture = "--capture";
    public const string Read = "--read";
    public const string ReadFile = "--read-file";
    public const string Lang = "--lang";
    public const string Roi = "--roi";
    public const string CompileIr = "--compile-ir";
    public const string Plan = "--plan";
    public const string Keep = "--keep";
    public const string Sentinels = "--sentinels";
    public const string Rois = "--rois";
    public const string Loops = "--loops";
    public const string Template = "--template";
    public const string Observe = "--observe";
    // observe-only 录制：抓帧+按键时间戳，纯旁观不发输入
    public const string Record = "--record";
    public const string IntervalMs = "--interval-ms";
    public const string Window = "--window";
    public const string Loop = "--loop";
    public const string Pick = "--pick";
    // 离线帧跑小地图空间读数，真机前先验逻辑
    public const string SpatialFrame = "--spatial-frame";
    // 直接抓窗口跑小地图空间读数，不需要MCP
    public const string SpatialWindow = "--spatial-window";
    public const string At = "--at";
    public const string Radius = "--radius";
    public const string Arm = "--arm";
    public const string Out = "--out";
    public const string Snapshot = "--snapshot";
    public const string OnlyChanged = "--only-changed";
    public const string Ask = "--ask";
    public const string Mcp = "--mcp";
    public const string RecoverTemplate = "--recover-template";
    public const string RunPlan = "run-plan";
    // 跳过前面的步骤从某一步开始，仅run-plan可用
    public const string GoOn = "--go-on";
    public const string SupervisePlan = "--supervise-plan";
    public const string SweepJobs = "--sweep-jobs";
    public const string JobDir = "--job-dir";
    // 断点续跑:每步成功后写断点,失败重启后从断点恢复
    public const string Checkpoint = "--checkpoint";
    public const string ResumeFrom = "--resume-from";
    public const string CriticRequest = "--critic-request";
    public const string ApplyCritic = "--apply-critic";
    public const string RestoreCritic = "--restore-critic";
    public const string Critic = "--critic";
    public const string CriticMaxAttempts = "--critic-max-attempts";
    public const string MaxItems = "--max-items";
    public const string Until = "--until";
    public const string Init = "--init";
    public const string Name = "--name";
    public const string Force = "--force";
    public const string ListWindows = "--list-windows";
    public const string Check = "--check";
    public const string CheckPlan = "--check-plan";
    public const string PatchPlan = "--patch-plan";
    public const string PatchFile = "--patch-file";
    public const string Reflect = "--reflect";
    public const string ShortHelp = "-h";
    public const string Help = "--help";
}

public static class Cli
{
    public static CliOptions Parse(string[] args)
    {
        string? config = null;
        string? normal = null;
        string? buildDir = null;
        string? trace = null;
        int ticks = 8;
        bool list = false;
        bool check = false;
        string? checkPlanPath = null;
        string? patchPlanPath = null;
        string? patchFilePath = null;
        string? reflectPlanPath = null;
        bool help = false;
        bool deps = false;
        string? captureWindow = null;
        bool listWindows = false;
        string? readWindow = null;
        string? readFilePath = null;
        string? lang = null;
        string? roi = null;
        string? observeWindow = null;
        string? outPath = null;
        string? snapshot = null;
        bool onlyChanged = false;
        string? initSlug = null;
        string? gameName = null;
        bool force = false;
        string? template = null;
        string? compileSource = null;
        string? planPath = null;
        string? keep = null;
        string? sentinels = null;
        string? rois = null;
        string? loops = null;
        string? episodeWindow = null;
        string? loopId = null;
        string? pickPath = null;
        string? recordWindow = null;
        int recordIntervalMs = 33;
        string? spatialPath = null;
        string? spatialWindow = null;
        string? pickAt = null;
        int pickRadius = 20;
        bool arm = false;
        bool mcp = false;
        bool hasCompile = false;
        bool askPrompt = false;
        string? recoverTemplate = null;
        string? runPlanPath = null;
        bool runPlanCommand = false;
        string? goOn = null;
        string? supervisePlanPath = null;
        string? jobDir = null;
        string? checkpointPath = null;
        string? resumeFrom = null;
        string? criticRequestPath = null;
        string? applyCriticPlanPath = null;
        string? restoreCriticPlanPath = null;
        bool criticMode = false;
        int? criticMaxAttempts = null;
        string? sweepJobs = null;
        int? maxItems = null;
        string? until = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case CliFlags.Config when i + 1 < args.Length:
                    config = args[++i];
                    break;
                case CliFlags.Normal when i + 1 < args.Length:
                    normal = args[++i];
                    break;
                case CliFlags.Compile when i + 1 < args.Length:
                    buildDir = args[++i];
                    break;
                case CliFlags.Trace when i + 1 < args.Length:
                    trace = args[++i];
                    break;
                case CliFlags.Ticks when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsed):
                    ticks = parsed;
                    i++;
                    break;
                case CliFlags.List:
                    list = true;
                    break;
                case CliFlags.Deps:
                    deps = true;
                    break;
                case CliFlags.Capture:
                    if (i + 1 < args.Length)
                    {
                        captureWindow = args[++i];
                    }
                    else
                    {
                        listWindows = true;
                    }

                    break;
                case CliFlags.Read when i + 1 < args.Length:
                    readWindow = args[++i];
                    break;
                case CliFlags.Read:
                    listWindows = true;
                    break;
                case CliFlags.ReadFile when i + 1 < args.Length:
                    readFilePath = args[++i];
                    break;
                case CliFlags.ReadFile:
                    Console.Error.WriteLine("缺少 BMP 文件: --read-file <path.bmp>");
                    readFilePath = "";
                    break;
                case CliFlags.Lang when i + 1 < args.Length:
                    lang = args[++i];
                    break;
                case CliFlags.Roi when i + 1 < args.Length:
                    roi = args[++i];
                    break;
                case CliFlags.CompileIr when i + 1 < args.Length:
                    hasCompile = true;
                    compileSource = args[++i];
                    break;
                case CliFlags.CompileIr:
                    Console.Error.WriteLine("缺少源配置: --compile-ir <path|slug>");
                    hasCompile = true;
                    compileSource = "";
                    break;
                case CliFlags.Plan when i + 1 < args.Length:
                    planPath = args[++i];
                    break;
                case CliFlags.Keep when i + 1 < args.Length:
                    keep = args[++i];
                    break;
                case CliFlags.Sentinels when i + 1 < args.Length:
                    sentinels = args[++i];
                    break;
                case CliFlags.Rois when i + 1 < args.Length:
                    rois = args[++i];
                    break;
                case CliFlags.Loops when i + 1 < args.Length:
                    loops = args[++i];
                    break;
                case CliFlags.Template when i + 1 < args.Length:
                    template = args[++i];
                    break;
                case CliFlags.Observe when i + 1 < args.Length:
                    observeWindow = args[++i];
                    break;
                case CliFlags.Record when i + 1 < args.Length:
                    recordWindow = args[++i];
                    break;
                case CliFlags.IntervalMs when i + 1 < args.Length && int.TryParse(args[i + 1], out int intervalParsed):
                    recordIntervalMs = intervalParsed;
                    i++;
                    break;
                case CliFlags.Window when i + 1 < args.Length:
                    episodeWindow = args[++i];
                    break;
                case CliFlags.Loop when i + 1 < args.Length:
                    loopId = args[++i];
                    break;
                case CliFlags.Pick when i + 1 < args.Length:
                    pickPath = args[++i];
                    break;
                case CliFlags.SpatialFrame when i + 1 < args.Length:
                    spatialPath = args[++i];
                    break;
                case CliFlags.SpatialWindow when i + 1 < args.Length:
                    spatialWindow = args[++i];
                    break;
                case CliFlags.At when i + 1 < args.Length:
                    pickAt = args[++i];
                    break;
                case CliFlags.Radius when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedRadius):
                    pickRadius = parsedRadius;
                    i++;
                    break;
                case CliFlags.Arm:
                    arm = true;
                    break;
                case CliFlags.Mcp:
                    mcp = true;
                    break;
                case CliFlags.Out when i + 1 < args.Length:
                    outPath = args[++i];
                    break;
                case CliFlags.Snapshot when i + 1 < args.Length:
                    snapshot = args[++i];
                    break;
                case CliFlags.OnlyChanged:
                    onlyChanged = true;
                    break;
                case CliFlags.Ask:
                    askPrompt = true;
                    break;
                case CliFlags.RecoverTemplate when i + 1 < args.Length:
                    recoverTemplate = args[++i];
                    break;
                case CliFlags.RecoverTemplate:
                    Console.Error.WriteLine("缺少IR文件: --recover-template <ir.json>");
                    recoverTemplate = "";
                    break;
                case CliFlags.Init when i + 1 < args.Length:
                    initSlug = args[++i];
                    break;
                case CliFlags.Init:
                    Console.Error.WriteLine("缺少游戏标识: --init <slug>");
                    initSlug = "";
                    break;
                case CliFlags.Name when i + 1 < args.Length:
                    gameName = args[++i];
                    break;
                case CliFlags.Force:
                    force = true;
                    break;
                case CliFlags.ListWindows:
                    listWindows = true;
                    break;
                case CliFlags.Check:
                    check = true;
                    break;
                case CliFlags.CheckPlan when i + 1 < args.Length:
                    checkPlanPath = args[++i];
                    break;
                case CliFlags.CheckPlan:
                    Console.Error.WriteLine("缺少 plan 文件: --check-plan <path>");
                    checkPlanPath = "";
                    break;
                case CliFlags.PatchPlan when i + 1 < args.Length:
                    patchPlanPath = args[++i];
                    break;
                case CliFlags.PatchPlan:
                    Console.Error.WriteLine("缺少 plan 文件: --patch-plan <path>");
                    patchPlanPath = "";
                    break;
                case CliFlags.PatchFile when i + 1 < args.Length:
                    patchFilePath = args[++i];
                    break;
                case CliFlags.PatchFile:
                    Console.Error.WriteLine("缺少补丁描述: --patch-file <patch.json>");
                    patchFilePath = "";
                    break;
                case CliFlags.Reflect when i + 1 < args.Length:
                    reflectPlanPath = args[++i];
                    break;
                case CliFlags.Reflect:
                    Console.Error.WriteLine("缺少 plan 文件: --reflect <plan.json>");
                    reflectPlanPath = "";
                    break;
                case CliFlags.RunPlan when i == 0:
                    runPlanCommand = true;
                    if (i + 1 < args.Length) { runPlanPath = args[++i]; }
                    else
                    {
                        Console.Error.WriteLine("缺少 plan 文件: run-plan <plan.json>");
                        runPlanPath = "";
                    }
                    break;
                case CliFlags.GoOn when i + 1 < args.Length:
                    goOn = args[++i];
                    break;
                case CliFlags.GoOn:
                    Console.Error.WriteLine("缺少序号: --go-on <n> 或 --go-on loop.steps:<n>");
                    goOn = "";
                    break;
                case CliFlags.SupervisePlan when i + 1 < args.Length:
                    supervisePlanPath = args[++i];
                    break;
                case CliFlags.JobDir when i + 1 < args.Length:
                    jobDir = args[++i];
                    break;
                case CliFlags.Checkpoint when i + 1 < args.Length:
                    checkpointPath = args[++i];
                    break;
                case CliFlags.ResumeFrom when i + 1 < args.Length:
                    resumeFrom = args[++i];
                    break;
                case CliFlags.CriticRequest when i + 1 < args.Length:
                    criticRequestPath = args[++i];
                    break;
                case CliFlags.ApplyCritic when i + 1 < args.Length:
                    applyCriticPlanPath = args[++i];
                    break;
                case CliFlags.RestoreCritic when i + 1 < args.Length:
                    restoreCriticPlanPath = args[++i];
                    break;
                case CliFlags.Critic:
                    criticMode = true;
                    break;
                case CliFlags.CriticMaxAttempts when i + 1 < args.Length
                    && int.TryParse(args[i + 1], out int parsedCritic):
                    criticMaxAttempts = parsedCritic;
                    i++;
                    break;
                case CliFlags.SweepJobs when i + 1 < args.Length && !args[i + 1].StartsWith("--"):
                    sweepJobs = args[++i];
                    break;
                case CliFlags.SweepJobs:
                    sweepJobs = "";
                    break;
                case CliFlags.MaxItems when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedItems):
                    maxItems = parsedItems;
                    i++;
                    break;
                case CliFlags.Until when i + 1 < args.Length:
                    until = args[++i];
                    break;
                case CliFlags.Help:
                case CliFlags.ShortHelp:
                    help = true;
                    break;
                default:
                    if (runPlanCommand)
                    {
                        Console.Error.WriteLine("run-plan 只接受一个 plan JSON 文件路径");
                        runPlanPath = "";
                    }
                    else
                    {
                        Console.Error.WriteLine($"未知参数: {args[i]}");
                    }
                    break;
            }
        }

        CompilePlanOptions? compile = hasCompile
            ? new CompilePlanOptions(compileSource, planPath, keep, sentinels, rois, loops)
            : null;

        return new CliOptions(config, list, check, help, normal, buildDir, trace, Math.Clamp(ticks, 1, 1000), deps, captureWindow, listWindows, readWindow, lang, roi, observeWindow, outPath, snapshot, onlyChanged, initSlug, gameName, force, template, compile)
        {
            RecordWindow = recordWindow,
            RecordIntervalMs = Math.Clamp(recordIntervalMs, 0, 1000),
            EpisodeWindow = episodeWindow,
            LoopId = loopId,
            CheckPlanPath = checkPlanPath,
            PatchPlanPath = patchPlanPath,
            PatchFilePath = patchFilePath,
            ReflectPlanPath = reflectPlanPath,
            ReadFilePath = readFilePath,
            PickPath = pickPath,
            SpatialFramePath = spatialPath,
            SpatialWindowTitle = spatialWindow,
            PickAt = pickAt,
            PickRadius = pickRadius,
            Arm = arm,
            Mcp = mcp,
            AskPrompt = askPrompt,
            RecoverTemplate = recoverTemplate,
            RunPlanPath = runPlanPath,
            GoOn = goOn,
            SupervisePlanPath = supervisePlanPath,
            SweepJobsPath = sweepJobs,
            JobDir = jobDir,
            CheckpointPath = checkpointPath,
            ResumeFrom = resumeFrom,
            CriticRequestPath = criticRequestPath,
            ApplyCriticPlanPath = applyCriticPlanPath,
            RestoreCriticPlanPath = restoreCriticPlanPath,
            CriticMode = criticMode,
            CriticMaxAttempts = criticMaxAttempts,
            MaxItems = maxItems,
            Until = until
        };
    }

    public static void PrintStage(int index, string text) => Console.WriteLine($"  [{index}/7] {text}");

    public static void PrintWindows(IReadOnlyList<(IntPtr Hwnd, string Title)> windows)
    {
        Console.WriteLine($"可见窗口，共 {windows.Count} 个（用 aga --capture \"<标题>\" 选定）");
        Console.WriteLine();
        foreach ((IntPtr hwnd, string title) in windows)
        {
            Console.WriteLine($"  {hwnd.ToInt64():X16}  {title}");
        }
    }

    public static void PrintReading(string title, IReadOnlyList<OcrBox> boxes, int frameW, int frameH)
    {
        Console.WriteLine($"屏幕读数：{title}，共 {boxes.Count} 行（前为像素坐标，pct为归一化占比）");
        Console.WriteLine();
        for (int i = 0; i < boxes.Count; i++)
        {
            OcrBox box = boxes[i];
            var rect = new PixelRect((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height);
            double[] pct = rect.ToPct(frameW, frameH);
            string relative = pct.Length == 4
                ? $"{pct[0]:F3},{pct[1]:F3} {pct[2]:F3}×{pct[3]:F3}"
                : "无";
            Console.WriteLine($"  {i + 1,2}. [{box.X,6:F0},{box.Y,6:F0} {box.Width,5:F0}×{box.Height,4:F0}]  pct={relative}  {box.Text}");
        }
    }

    public static void PrintDependencies(IReadOnlyList<DependencyCall> calls)
    {
        Console.WriteLine($"依赖清单，共 {DependencyCatalog.Items.Count} 项");
        Console.WriteLine();
        Console.WriteLine($"{"ID",-24} {"进程",-10} {"阶段",-9} {"类型",-16} {"状态",-8} {"P0",-4} 安装来源");
        Console.WriteLine(new string('-', 118));
        foreach (DependencyDescriptor item in DependencyCatalog.Items)
        {
            Console.WriteLine(
                $"{item.Id,-24} {item.Process,-10} {item.Phase,-9} {item.Kind,-16} " +
                $"{item.Status,-8} {(item.P0 ? "是" : "否"),-4} {item.Install}");
        }

        Console.WriteLine();
        Console.WriteLine("运行期依赖调用骨架（清单状态来自上表，探针形态是本次调用用的实现）:");
        Console.WriteLine($"  {"ID",-24} {"清单状态",-12} {"探针形态",-12} {"本次可用",-12} 作用");
        foreach (DependencyCall call in calls)
        {
            Console.WriteLine(
                $"  {call.Id,-24} {call.DeclaredStatus,-12} {call.ProbeKind,-12} "
                + $"{call.Available,-12} {call.Effect}");
        }
    }

    public static void PrintErrors(IReadOnlyList<string> errors)
    {
        Console.Error.WriteLine($"配置校验失败，共 {errors.Count} 项:");
        foreach (string error in errors)
        {
            Console.Error.WriteLine("  - " + error);
        }
    }

    public static void PrintCatalog()
    {
        Console.WriteLine($"配置项清单，共 {ConfigCatalog.Items.Count} 项");
        Console.WriteLine();
        Console.WriteLine($"{"路径",-46} {"来源",-12} {"必填",-6} 说明");
        Console.WriteLine(new string('-', 110));
        foreach (ConfigItem item in ConfigCatalog.Items)
        {
            Console.WriteLine(
                $"{item.Path,-46} {ConfigCatalog.OwnerLabel(item.Owner),-12} {(item.Required ? "是" : "否"),-6} {item.Purpose}");
        }
    }

    public static void PrintSummary(LoadResult load, EpisodeResult result, bool replayOk)
    {
        Console.WriteLine();
        Console.WriteLine($"  hash      {load.ContentHash}");
        Console.WriteLine($"  ticks     {result.Ticks}");
        Console.WriteLine($"  actions   {result.Actions}");
        Console.WriteLine($"  suspended {result.Suspended}");
        if (result.Failure.StopReason is { } stop)
        {
            string detail = stop.Category == FailureCategory.Gap
                ? $"gap x{result.Failure.Gaps}"
                : $"fault recoverable={stop.Recoverable}";
            Console.WriteLine($"  stop      {stop.Code} ({detail}) @tick{stop.Tick} {stop.LoopId}");
        }
        foreach (TriageHit hit in result.Failure.Triage)
        {
            Console.WriteLine($"  triage    {hit.Class} {hit.Action} [{hit.Signal}] {hit.Evidence}");
        }
        Console.WriteLine($"  replay    {(replayOk ? "match" : "MISMATCH")}");
    }

    public static void PrintHelp()
    {
        Console.WriteLine("aga - AutoGameAssistant 启动入口");
        Console.WriteLine();
        Console.WriteLine("  --init <slug>        从模板生成候选池(config/<slug>/game.json)，验证状态归零");
        Console.WriteLine("  --template <文件>    配合--init指定模板名，默认 template.json");
        Console.WriteLine("  --name <显示名>      配合--init设置游戏显示名，不给则用slug");
        Console.WriteLine("  --force              配合--init/--compile-ir覆盖已存在的文件");
        Console.WriteLine("  --compile-ir <文件>  编译期裁剪候选池，剔除多余项并拼接loop，产出 .ir.json");
        Console.WriteLine("  --plan <文件>        编译计划JSON：keep_* 减法 + add_* 加法 + loops 拼接顺序");
        Console.WriteLine("  --keep <id,id,...>   直接指定保留的semantic元素，等价于模型提名");
        Console.WriteLine("  --sentinels <id,..>  保留的像素哨兵");
        Console.WriteLine("  --rois <id,...>      保留的ROI（哨兵引用的ROI会自动补上）");
        Console.WriteLine("  --loops <id,id,..>   保留并串联的loop顺序");
        Console.WriteLine("  --recover-template <ir> 把IR反哺成半通用模板(保留文字锚点与流程,清空坐标/哨兵/颜色)");
        Console.WriteLine("                       默认写 build/template.generated.json，人审后再合并进 config/template.json");
        Console.WriteLine("  --config <path>      加载并校验配置，再跑一段假帧 episode");
        Console.WriteLine("  --list               列出需要配置什么");
        Console.WriteLine("  --deps               列出全部依赖并调用运行期依赖骨架");
        Console.WriteLine("  --check              只加载与校验，输出 ok 或错误列表");
        Console.WriteLine("  --normal <path>      输出规范(归一化) JSON");
        Console.WriteLine("  --compile <dir>      过滤 hypothesis 后写 build/manifest.json");
        Console.WriteLine("  --trace <path>       追加写 JSONL trace，不给则不落盘");
        Console.WriteLine("  --ticks <n>          假 episode 的 tick 数，默认 8");
        Console.WriteLine("  --window <标题>      让 --ticks 走真实窗口：捕获→逐ROI OCR→元素表→决策");
        Console.WriteLine("  --loop <id>          显式指定起始环，可跑Hypothesis的编译产物，不给则只认verified");
        Console.WriteLine("  --arm                配合--window真发键(SendInput)，不给只记录，F12急停");
        Console.WriteLine("  --capture <标题>     抓取指定(标题含该串)窗口 N 帧并dump RoiFrame 统计(本机实测 WGC)");
        Console.WriteLine("  --capture            不带标题则列出当前可见窗口标题，方便挑选");
        Console.WriteLine("  --read <标题>        抓该窗口一帧并做OCR，输出文本行与包围盒(读懂屏幕)");
        Console.WriteLine("  --read               不带标题则列出当前可见窗口标题，方便挑选");
        Console.WriteLine("  --read-file <bmp>    离线读32位BMP做OCR，输出结构化JSON(文字/置信度/box/耗时)，不抓窗口");
        Console.WriteLine("  --lang <tag>         指定OCR语言(如zh-Hans/en-US)，不给则用系统用户语言");
        Console.WriteLine("  --roi <x,y,w,h>     只识别该矩形区域，不给则整帧");
        Console.WriteLine("  --observe <标题>     按IR连续观测窗口，每帧输出一行确定性JSON");
        Console.WriteLine("  --record <标题>      observe-only录制：抓帧存BMP+记按键时间戳，纯旁观不发输入");
        Console.WriteLine("  --interval-ms <n>    配合--record的每拍间隔，默认33，0为不限速");
        Console.WriteLine("  --out <文件>         配合--observe把JSONL写到文件，配合--recover-template指定模板输出路径");
        Console.WriteLine("  --snapshot <文件>    配合--read/--observe把首帧存成BMP(标定颜色与图标模板用)");
        Console.WriteLine("  --pick <bmp>         从截图采样一块区域的颜色，输出可粘贴的哨兵配置");
        Console.WriteLine("  --spatial-frame <bmp> 离线帧跑小地图空间读数：朝向/目标方位/可走距离+走或转(dx)");
        Console.WriteLine("  --at <x,y>           采样中心像素坐标，不给则采样整帧");
        Console.WriteLine("  --radius <n>         采样半径像素，默认20");
        Console.WriteLine("  --only-changed       配合--observe，画面无变化的帧只留tick与digest");
        Console.WriteLine("  --ask                配合--config/--window:输出提示词+配置+屏幕OCR,整段丢给网页模型出plan");
        Console.WriteLine("  --mcp                stdio上跑MCP server,暴露observe/click/press给外部harness");
        Console.WriteLine("  run-plan <plan.json> 执行结构化扫描plan,逐卡OCR检查锚点并输出JSON结果");
        Console.WriteLine("  --go-on <n>          配run-plan跳过start_steps前n步(0起)，用loop.steps:<n>跳过每轮前n步");
        Console.WriteLine("  --check-plan <path>  纯离线校验plan合法性,返回全部错误与lint警告,不执行");
        Console.WriteLine("  --patch-plan <path>  配 --patch-file 按补丁改单步,只允许replace/insert/delete,全局段禁改");
        Console.WriteLine("  --patch-file <文件>  补丁描述{op,section,index,step,min_index,baseline,dry_run}");
        Console.WriteLine("  --reflect <plan.json> 循环监督走位:读小地图报停滞/偏航/到达/丢失,不接管方向,Ctrl+C退出");
        Console.WriteLine("  --checkpoint <file>      配run-plan每步成功写断点到该文件,失败重启后可续跑");
        Console.WriteLine("  --resume-from <file>     配run-plan从断点续跑,plan原文hash一致才认旧断点");
        Console.WriteLine("  --supervise-plan <plan.json> 配 --job-dir 后台守护该plan,失败写 needs_help");
        Console.WriteLine("  --sweep-jobs [目录]  清扫孤儿job:running且pid已死且updated_at陈旧,补写terminated");
        Console.WriteLine("  --max-items <n>      配 --supervise-plan,累计完成条目达到n就收尾退出");
        Console.WriteLine("  --until <时间>       配 --supervise-plan,到该时间收尾退出,ISO或本地时间字符串");
        Console.WriteLine("  --critic-request <file> 配run-plan,步骤失败/挂起写信息隔离现场包到该文件");
        Console.WriteLine("  --critic             配 --supervise-plan,失败改写 needs_critic 并带现场包路径交给外部agent");
        Console.WriteLine("  --critic-max-attempts <n> 配 --critic,critic轮次上限(默认3),超限写 needs_help");
        Console.WriteLine("  --apply-critic <plan>  配 --patch-file 应用critic单步补丁并重锚断点hash");
        Console.WriteLine("  --restore-critic <plan> 回滚plan到补丁前副本并重锚断点hash");
        Console.WriteLine("  --list-windows       列出当前可见窗口标题(hwnd)");
        Console.WriteLine("  --help               显示本帮助");
        Console.WriteLine();
        Console.WriteLine("示例:");
        Console.WriteLine("  aga --init example --name \"Example Game\"");
        Console.WriteLine("  aga --compile-ir config/game.example.json --keep primary_button,nav_label --loops enter_mode,select_event");
        Console.WriteLine("  aga --compile-ir config/game.blank.json --plan build/plan.json   # 空池走add_*加法");
        Console.WriteLine("  aga --config config/game.example.ir.json --check");
        Console.WriteLine("  aga --recover-template config/game.example.ir.json   # IR→半通用模板候选");
        Console.WriteLine("  aga --config config/game.blank.ir.json --ticks 20 --loop start  # 跑Hypothesis产物");
        Console.WriteLine("  aga --observe \"<窗口标题>\" --config config/game.example.ir.json --ticks 30 --out build/observe.jsonl");
        Console.WriteLine("  aga run-plan config/asphalt/season-series.plan.json");
        Console.WriteLine("  aga run-plan config/asphalt/daily-reward.plan.json --go-on 4  # 从start_steps第4步起");
        Console.WriteLine("  aga --list");
        Console.WriteLine("  aga --list-windows");
        Console.WriteLine("  aga --capture");
        Console.WriteLine("  aga --read \"<窗口标题>\"");
        Console.WriteLine("  aga --read \"<窗口标题>\" --lang en-US --roi 0,0,900,700");
        Console.WriteLine("  aga --read-file build/snapshot.bmp   # 离线OCR,结果JSON可重复");
        Console.WriteLine("  aga --config config/game.example.json --check");
        Console.WriteLine("  aga --config config/game.example.json --trace build/trace.jsonl");
        Console.WriteLine("  aga -i                    # 提名向导:目标→窗口→基线,产出IR");
    }
}
