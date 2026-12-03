using System.Text;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Core;

// 参数的候选来源，Template严格选择，其余路径类可回退手输
public enum ChoiceKind
{
    None,
    Template,
    GameConfig,
    IrConfig,
    AnyConfig,
    Plan,
    Bitmap
}

// Flag带值或开关
public sealed record ParamDef(
    string Flag,
    string Prompt,
    bool Required = false,
    string? Default = null,
    bool EmitFlagWhenEmpty = false,
    bool IsSwitch = false,
    ChoiceKind Choice = ChoiceKind.None,
    bool LongText = false,
    bool Confirm = false);

// Fixed是无值固定开关，Params是逐项问答
public sealed record CommandDef(
    string Name,
    string Hint,
    IReadOnlyList<string> Fixed,
    IReadOnlyList<ParamDef> Params);

// 一次已执行的命令，留作导出脚本的输入
public sealed record SessionCommand(CommandDef Command, IReadOnlyList<string?> Answers);

// ASCII行+需要落盘的sidecar文件
public sealed record SidecarFile(string Path, string Text);

public sealed record ExportPlan(IReadOnlyList<string> Lines, IReadOnlyList<SidecarFile> Files);

// 全部CLI模式的问答规格，与Bootstrap的分派顺序一一对应
public static class CommandCatalog
{
    public static readonly IReadOnlyList<CommandDef> All =
    [
        new("init", "从模板生成游戏候选池", [],
        [
            new(CliFlags.Init, "游戏标识slug", Required: true),
            new(CliFlags.Name, "显示名(回车用slug)"),
            new(CliFlags.Template, "模板(输入序号或回车用默认)", Default: ConfigInitializer.TemplateName, Choice: ChoiceKind.Template),
            new(CliFlags.Force, "覆盖已存在文件(y/N)", IsSwitch: true)
        ]),
        new("compile-ir", "裁剪候选池并拼接loop产出IR", [],
        [
            new(CliFlags.CompileIr, "源配置", Required: true, Choice: ChoiceKind.GameConfig),
            new(CliFlags.Plan, "编译计划JSON(回车不用)", Choice: ChoiceKind.Plan),
            new(CliFlags.Keep, "保留的semantic元素id,逗号分隔"),
            new(CliFlags.Sentinels, "保留的哨兵id,逗号分隔"),
            new(CliFlags.Rois, "保留的ROI id,逗号分隔"),
            new(CliFlags.Loops, "串联的loop顺序,逗号分隔"),
            new(CliFlags.Force, "覆盖已存在IR(y/N)", IsSwitch: true)
        ]),
        new("recover-template", "IR反哺半通用模板(留文字清坐标)", [],
        [
            new(CliFlags.RecoverTemplate, "IR配置", Required: true, Choice: ChoiceKind.IrConfig),
            new(CliFlags.Out, "输出路径(回车 build/template.generated.json)"),
            new(CliFlags.Template, "基准模板(输入序号或回车用默认)", Default: ConfigInitializer.TemplateName, Choice: ChoiceKind.Template),
            new(CliFlags.Force, "覆盖已存在文件(y/N)", IsSwitch: true)
        ]),
        new("check", "只加载并校验配置", [CliFlags.Check],
        [
            new(CliFlags.Config, "配置", Required: true, Choice: ChoiceKind.AnyConfig)
        ]),
        new("episode", "跑一段假帧episode", [],
        [
            new(CliFlags.Config, "配置", Required: true, Choice: ChoiceKind.AnyConfig),
            new(CliFlags.Ticks, "tick数", Default: "8"),
            new(CliFlags.Loop, "起始loop id(回车用配置默认)"),
            new(CliFlags.Normal, "规范化JSON输出(回车不写)"),
            new(CliFlags.Compile, "manifest输出目录(回车不写)"),
            new(CliFlags.Trace, "JSONL trace(回车不落盘)")
        ]),
        new("window", "真实窗口跑episode(可--arm真发键)", [],
        [
            new(CliFlags.Config, "IR配置", Required: true, Choice: ChoiceKind.IrConfig),
            new(CliFlags.Window, "窗口标题子串", Required: true),
            new(CliFlags.Ticks, "tick数", Default: "8"),
            new(CliFlags.Loop, "起始loop id(回车用配置默认)"),
            new(CliFlags.Arm, "真发键SendInput(y/N)", IsSwitch: true),
            new(CliFlags.Trace, "JSONL trace(回车不落盘)")
        ]),
        new("capture", "抓窗口N帧统计,标题留空则列窗口", [],
        [
            new(CliFlags.Capture, "窗口标题子串(回车列窗口)", EmitFlagWhenEmpty: true),
            new(CliFlags.Ticks, "抓取帧数", Default: "8")
        ]),
        new("read", "抓一帧做OCR,标题留空则列窗口", [],
        [
            new(CliFlags.Read, "窗口标题子串(回车列窗口)", EmitFlagWhenEmpty: true),
            new(CliFlags.Lang, "OCR语言tag(回车用系统语言)"),
            new(CliFlags.Roi, "只识别区域x,y,w,h(回车整帧)"),
            new(CliFlags.Snapshot, "首帧存BMP(回车不存)")
        ]),
        new("observe", "按IR连续观测窗口写JSONL", [],
        [
            new(CliFlags.Observe, "窗口标题子串", Required: true),
            new(CliFlags.Config, "IR配置", Required: true, Choice: ChoiceKind.IrConfig),
            new(CliFlags.Ticks, "观测帧数", Default: "8"),
            new(CliFlags.Out, "JSONL输出(回车到stdout)"),
            new(CliFlags.Snapshot, "首帧存BMP(回车不存)"),
            new(CliFlags.OnlyChanged, "只记变化帧(y/N)", IsSwitch: true),
            new(CliFlags.Lang, "OCR语言tag(回车用系统语言)")
        ]),
        new("nominate", "一句目标→模型薄提名→plan(可并入已有配置)", [],
        [
            new(CliFlags.Nominate, "目标描述(支持@clip从剪贴板粘贴)", Required: true, LongText: true),
            new(CliFlags.GameId, "游戏标识(给了则直接产出首版IR,回车留空只出plan)"),
            new(CliFlags.NominateWindow, "供OCR补坐标的窗口标题(回车跳过)"),
            new(CliFlags.Config, "基线配置", Choice: ChoiceKind.AnyConfig, Confirm: true),
            new(CliFlags.ModelDir, "模型目录", Default: "models"),
            new(CliFlags.Port, "server端口", Default: "18081"),
            new(CliFlags.Lang, "OCR语言tag(回车用系统语言)"),
            new(CliFlags.Force, "覆盖已存在IR(y/N)", IsSwitch: true)
        ]),
        new("record", "分阶段录制:每步抓帧让小模型选动作,攒成IR", [],
        [
            new(CliFlags.Record, "目标描述(支持@clip从剪贴板粘贴)", Required: true, LongText: true),
            new(CliFlags.GameId, "游戏标识(产物落game.<id>.ir.json)", Required: true),
            new(CliFlags.RecordWindow, "游戏窗口标题(每步抓这一屏)", Required: true),
            new(CliFlags.ModelDir, "模型目录", Default: "models"),
            new(CliFlags.Port, "server端口", Default: "18081"),
            new(CliFlags.Lang, "OCR语言tag(回车用系统语言)"),
            new(CliFlags.Force, "覆盖已存在IR(y/N)", IsSwitch: true)
        ]),
        new("pick", "从截图采样生成哨兵配置", [],
        [
            new(CliFlags.Pick, "BMP截图", Required: true, Choice: ChoiceKind.Bitmap),
            new(CliFlags.At, "采样中心x,y(回车整帧)"),
            new(CliFlags.Radius, "采样半径", Default: "20")
        ]),
        new("list", "列出配置项清单", [CliFlags.List], []),
        new("deps", "列出依赖并调用运行期探针", [CliFlags.Deps], []),
        new("windows", "列出当前可见窗口", [CliFlags.ListWindows], []),
        new("help", "显示完整帮助", [CliFlags.Help], [])
    ];

    public static CommandDef? Find(string key)
    {
        for (int i = 0; i < All.Count; i++)
        {
            if (key == (i + 1).ToString() || key == All[i].Name) { return All[i]; }
        }

        return null;
    }
}

// 问答结果→args与等价命令行的纯拼装，不碰IO便于测试
public static class ArgAssembler
{
    public static string[] BuildArgs(CommandDef command, IReadOnlyList<string?> answers)
    {
        List<string> args = new(command.Fixed);
        for (int i = 0; i < command.Params.Count && i < answers.Count; i++)
        {
            ParamDef param = command.Params[i];
            string answer = answers[i]?.Trim() ?? "";
            if (param.IsSwitch)
            {
                if (IsYes(answer)) { args.Add(param.Flag); }
                continue;
            }

            if (answer.Length > 0)
            {
                args.Add(param.Flag);
                args.Add(answer);
            }
            else if (param.EmitFlagWhenEmpty)
            {
                // 空标题=列窗口，后续参数会被CLI贪心当标题，到此为止
                args.Add(param.Flag);
                break;
            }
        }

        return [.. args];
    }

    public static string FormatCommand(IEnumerable<string> args) =>
        string.Join(" ", args.Select(Quote));

    public static string BuildScript(IEnumerable<string> commandLines)
    {
        StringBuilder sb = new();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        // 脚本在build/下，回到导出时的工作目录，aga与sidecar相对路径才对得上
        sb.AppendLine("cd /d \"%~dp0..\"");
        foreach (string line in commandLines) { sb.AppendLine(line); }
        return sb.ToString();
    }

    // 非ASCII长文本落到sidecar，脚本里只留@路径，cmd重放不受编码影响
    public static ExportPlan PlanExport(IReadOnlyList<SessionCommand> history)
    {
        List<string> lines = [];
        List<SidecarFile> files = [];
        for (int i = 0; i < history.Count; i++)
        {
            SessionCommand item = history[i];
            string?[] answers = [.. item.Answers];
            for (int j = 0; j < item.Command.Params.Count && j < answers.Length; j++)
            {
                ParamDef param = item.Command.Params[j];
                string value = answers[j] ?? "";
                if (!param.LongText || !value.Any(c => c > 127)) { continue; }

                string rel = Path.Combine("build", "args", $"s{i + 1}_{param.Flag.TrimStart('-')}.txt");
                files.Add(new SidecarFile(rel, value));
                answers[j] = "@" + rel.Replace('\\', '/');
            }

            lines.Add("aga " + FormatCommand(BuildArgs(item.Command, answers)));
        }

        return new ExportPlan(lines, files);
    }

    public static bool IsYes(string answer) =>
        answer is "y" or "Y" or "1" or "yes" or "YES" or "是";

    // 空串用默认，数字按序号取，也可直接输入候选名
    // 纯数字越界一律视为无效（数字不可能是路径），其余输入在allowLiteral时原样返回
    public static string? ResolveChoice(
        string answer, IReadOnlyList<string> choices, string defaultAnswer, bool allowLiteral = false)
    {
        string input = answer.Trim();
        if (input.Length == 0) { return defaultAnswer; }
        if (int.TryParse(input, out int index))
        {
            return index >= 1 && index <= choices.Count ? choices[index - 1] : null;
        }

        if (choices.Contains(input, StringComparer.Ordinal)) { return input; }
        return allowLiteral ? input : null;
    }

    private static string Quote(string arg)
    {
        if (arg.Length > 0 && !arg.Any(char.IsWhiteSpace)) { return arg; }
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}

// 按ChoiceKind从config目录或工作目录列出可选项
public static class CandidateSource
{
    public static IReadOnlyList<string> List(ChoiceKind kind, string configStart, string workDir)
    {
        return kind switch
        {
            ChoiceKind.Template => ConfigInitializer.ListTemplates(configStart),
            ChoiceKind.GameConfig => ListGame(configStart, workDir, ir: false),
            ChoiceKind.IrConfig => ListGame(configStart, workDir, ir: true),
            ChoiceKind.AnyConfig => ListGame(configStart, workDir, ir: null),
            ChoiceKind.Plan => ListDir(Path.Combine(workDir, "build"), "*.json", workDir),
            ChoiceKind.Bitmap => ListBitmaps(workDir),
            _ => []
        };
    }

    // 返回相对workDir的路径，--config等不解析slug，必须能直接按路径打开
    private static IReadOnlyList<string> ListGame(string configStart, string workDir, bool? ir)
    {
        string? configDir = ConfigInitializer.FindConfigDir(configStart);
        if (configDir is null) { return []; }

        IEnumerable<string> paths = Directory.GetFiles(configDir, "game.*.json");
        if (ir == true)
        {
            paths = paths.Where(p => p.EndsWith(".ir.json", StringComparison.Ordinal));
        }
        else if (ir == false)
        {
            paths = paths.Where(p => !p.EndsWith(".ir.json", StringComparison.Ordinal));
        }

        return paths
            .Select(path => Path.GetRelativePath(workDir, path))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> ListDir(string dir, string pattern, string workDir)
    {
        if (!Directory.Exists(dir)) { return []; }
        return Directory.GetFiles(dir, pattern)
            .Select(path => Path.GetRelativePath(workDir, path))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> ListBitmaps(string workDir)
    {
        List<string> found = [];
        foreach (string dir in new[] { workDir, Path.Combine(workDir, "build") })
        {
            if (!Directory.Exists(dir)) { continue; }
            found.AddRange(Directory.GetFiles(dir, "*.bmp")
                .Select(path => Path.GetRelativePath(workDir, path)));
        }

        return found.OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }
}

// 目标→窗口→基线，其余命令走flags
public static class InteractiveShell
{
    internal const string CommandName = "nominate";

    public static int Run()
    {
        List<SessionCommand> history = [];
        PrintBanner();
        FlushInput();
        Console.WriteLine("  1. 一次性提名：一句目标 → 模型出plan");
        Console.WriteLine("  2. 逐步录制：每步抓帧 → 小模型选动作 → 攒成IR");
        Console.Write("选择(1/2): ");
        string mode = (Console.ReadLine() ?? "1").Trim();
        CommandDef command = CommandCatalog.Find(mode == "2" ? "record" : CommandName)!;
        while (true)
        {
            IReadOnlyList<string?>? answers = AskAll(command);
            if (answers is null) { break; }

            string[] args = ArgAssembler.BuildArgs(command, answers);
            string line = "aga " + ArgAssembler.FormatCommand(args);
            Console.WriteLine($"> {line}");
            history.Add(new SessionCommand(command, answers));
            try
            {
                int code = Bootstrap.Run(args);
                Console.WriteLine($"退出码 {code}");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"执行出错: {e.Message}");
            }

            FlushInput();
            Console.Write("再跑一次? (y/N): ");
            if (!ArgAssembler.IsYes(Console.ReadLine()?.Trim() ?? "")) { break; }
        }

        Export(history);
        return 0;
    }

    private static IReadOnlyList<string?>? AskAll(CommandDef command)
    {
        List<string?> answers = [];
        foreach (ParamDef param in command.Params)
        {
            string? answer = param.Choice == ChoiceKind.None
                ? AskOne(param)
                : AskChoice(param);
            if (answer is null) { return null; }
            answers.Add(answer);
        }

        return answers;
    }

    // 清掉缓冲里排队的按键，避免一次回车把后面几个问题连着跳过
    internal static void FlushInput()
    {
        try
        {
            while (Console.KeyAvailable) { Console.ReadKey(intercept: true); }
        }
        catch (InvalidOperationException)
        {
        }
        catch (IOException)
        {
        }
    }

    private static string? AskOne(ParamDef param)
    {
        string suffix = string.IsNullOrEmpty(param.Default) ? "" : $" [{param.Default}]";
        FlushInput();
        Console.Write($"  {param.Prompt}{suffix}: ");
        string? answer = Console.ReadLine();
        if (answer is null) { return null; }

        answer = answer.Trim();
        if (param.LongText)
        {
            if (TextInput.IsDirective(answer))
            {
                TextInput.TryResolve(answer, Directory.GetCurrentDirectory(), out string text, out string error);
                if (error.Length > 0)
                {
                    Console.WriteLine($"  {error}");
                    return AskOne(param);
                }

                answer = TextInput.ToSingleLine(text);
                Console.WriteLine($"  已读取 {text.Length} 字符: {TextInput.Preview(answer, 80)}");
            }

            switch (TextInput.Judge(answer))
            {
                case LongTextVerdict.Transcript:
                    Console.WriteLine("  这是终端回放，不是目标，请复制目标那句话，或把目标存成txt用@文件名");
                    return AskOne(param);
                case LongTextVerdict.Garbled:
                    Console.WriteLine("  内容里大量问号，像是终端编码坏了，请用 @clip 或把目标存成txt用@文件名");
                    return AskOne(param);
                case LongTextVerdict.TooLong:
                    Console.WriteLine($"  内容超过{TextInput.MaxChars}字符，可能不是一两句话的目标");
                    FlushInput();
                    Console.Write("  仍要使用? (y/N): ");
                    string? keep = Console.ReadLine();
                    if (!ArgAssembler.IsYes(keep?.Trim() ?? "")) { return AskOne(param); }
                    break;
            }
        }

        if (answer.Length == 0 && param.Required)
        {
            Console.WriteLine("  必填,已取消该命令");
            return null;
        }

        if (answer.Length == 0 && param.Default is not null)
        {
            answer = param.Default;
        }

        return answer;
    }

    private static string? AskChoice(ParamDef param)
    {
        if (param.Confirm)
        {
            FlushInput();
            Console.Write($"  要{param.Prompt}吗? (y/N): ");
            string? yes = Console.ReadLine();
            if (!ArgAssembler.IsYes(yes?.Trim() ?? ""))
            {
                Console.WriteLine("  已跳过");
                return "";
            }
        }

        IReadOnlyList<string> choices = CandidateSource.List(
            param.Choice, AppContext.BaseDirectory, Directory.GetCurrentDirectory());
        bool allowLiteral = param.Choice != ChoiceKind.Template;
        bool mustChoose = param.Required || param.Confirm;

        if (choices.Count == 0 && mustChoose)
        {
            Console.WriteLine($"  没有可选的{param.Prompt},已跳过");
            return "";
        }

        if (choices.Count > 0)
        {
            Console.WriteLine($"  可选{param.Prompt}:");
            for (int i = 0; i < choices.Count; i++)
            {
                Console.WriteLine($"    {i + 1}. {choices[i]}");
            }
        }

        string defaultAnswer = param.Default ?? "";
        string hint = defaultAnswer.Length > 0
            ? $"回车用{defaultAnswer}"
            : mustChoose ? "必填" : allowLiteral ? "回车留空" : "必填";
        while (true)
        {
            FlushInput();
            Console.Write($"  序号或名称[{hint}]: ");
            string? input = Console.ReadLine();
            if (input is null) { return null; }

            string? resolved = ArgAssembler.ResolveChoice(
                input, choices, defaultAnswer, allowLiteral);
            if (resolved is not null && resolved.Length == 0 && mustChoose)
            {
                Console.WriteLine("  必填,请选序号或名称");
                continue;
            }

            if (resolved is not null) { return resolved; }
            Console.WriteLine("  无效选择,请重新输入");
        }
    }

    private static void Export(IReadOnlyList<SessionCommand> history)
    {
        if (history.Count == 0) { return; }
        FlushInput();
        Console.Write("导出本次会话为脚本? [y/N]: ");
        string? answer = Console.ReadLine();
        if (!ArgAssembler.IsYes(answer?.Trim() ?? "")) { return; }

        ExportPlan plan = ArgAssembler.PlanExport(history);
        string path = Path.Combine("build", "interactive-session.cmd");
        try
        {
            foreach (SidecarFile file in plan.Files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
                File.WriteAllText(file.Path, file.Text, new UTF8Encoding(false));
            }

            Directory.CreateDirectory("build");
            File.WriteAllText(path, ArgAssembler.BuildScript(plan.Lines), new UTF8Encoding(false));
            Console.WriteLine($"已导出 {path}");
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"导出失败: {e.Message}");
        }
    }

    private static void PrintBanner()
    {
        Console.WriteLine("aga 向导：一次性提名 或 逐步录制");
        Console.WriteLine("每条命令执行前打印等价命令行，退出时可导出脚本复现");
    }
}
