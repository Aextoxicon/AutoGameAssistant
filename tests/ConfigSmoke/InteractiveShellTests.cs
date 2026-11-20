using AutoGameAssistant.Core;

namespace AutoGameAssistant.Tests;

// 交互模式的参数拼装与命令规格
public class InteractiveShellTests
{
    [Fact]
    public void Cli_Interactive_OffByDefault()
    {
        Assert.False(Cli.Parse([]).Interactive);
        Assert.False(Cli.Parse([CliFlags.Config, "game.json"]).Interactive);
    }

    [Theory]
    [InlineData(CliFlags.ShortInteractive)]
    [InlineData(CliFlags.Interactive)]
    public void Cli_Interactive_SwitchesOn(string flag)
    {
        Assert.True(Cli.Parse([flag]).Interactive);
        Assert.True(Cli.Parse([CliFlags.Config, "game.json", flag]).Interactive);
    }

    [Fact]
    public void Catalog_CoversAllBootstrapModes()
    {
        string[] modes = [CliFlags.Init, CliFlags.CompileIr, CliFlags.RecoverTemplate, CliFlags.Check, CliFlags.Config,
            CliFlags.Window, CliFlags.Capture, CliFlags.Read, CliFlags.Observe,
            CliFlags.Nominate, CliFlags.Pick, CliFlags.List, CliFlags.Deps,
            CliFlags.ListWindows, CliFlags.Help];
        HashSet<string> emitted = new(StringComparer.Ordinal);
        foreach (CommandDef command in CommandCatalog.All)
        {
            foreach (string flag in command.Fixed) { emitted.Add(flag); }
            foreach (ParamDef param in command.Params) { emitted.Add(param.Flag); }
        }

        foreach (string mode in modes)
        {
            Assert.True(emitted.Contains(mode), $"菜单未覆盖 {mode}");
        }
    }

    [Fact]
    public void Catalog_Flags_AllDeclaredInCliFlags()
    {
        HashSet<string> declared = typeof(CliFlags)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);

        foreach (CommandDef command in CommandCatalog.All)
        {
            foreach (string flag in command.Fixed)
            {
                Assert.True(declared.Contains(flag), $"菜单固定开关未声明: {flag}");
            }
            foreach (ParamDef param in command.Params)
            {
                Assert.True(declared.Contains(param.Flag), $"菜单参数未声明: {param.Flag}");
            }
        }
    }

    [Fact]
    public void CatalogCommands_ProduceArgsRecognizedByCli()
    {
        System.IO.TextWriter original = Console.Error;
        System.IO.StringWriter captured = new();
        try
        {
            Console.SetError(captured);
            foreach (CommandDef command in CommandCatalog.All)
            {
                string?[] answers = command.Params
                    .Select(p => p.IsSwitch ? "y" : "8")
                    .ToArray();
                Cli.Parse(ArgAssembler.BuildArgs(command, answers));
            }
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.DoesNotContain("未知参数", captured.ToString());
    }

    [Fact]
    public void Catalog_Find_ByIndexAndName()
    {
        Assert.Equal("init", CommandCatalog.Find("1")?.Name);
        Assert.Equal("init", CommandCatalog.Find("init")?.Name);
        Assert.Same(CommandCatalog.All[^1], CommandCatalog.Find(CommandCatalog.All.Count.ToString()));
        Assert.Null(CommandCatalog.Find("0"));
        Assert.Null(CommandCatalog.Find("nope"));
    }

    [Fact]
    public void BuildArgs_Init_WithSwitchAndOptional()
    {
        CommandDef init = CommandCatalog.Find("init")!;
        string[] args = ArgAssembler.BuildArgs(init, ["tutorial", "教程关卡", "", "y"]);
        Assert.Equal(["--init", "tutorial", "--name", "教程关卡", "--force"], args);
    }

    [Fact]
    public void BuildArgs_Init_SkipsEmptyOptional()
    {
        CommandDef init = CommandCatalog.Find("init")!;
        string[] args = ArgAssembler.BuildArgs(init, ["tutorial", "", "", ""]);
        Assert.Equal(["--init", "tutorial"], args);
    }

    [Fact]
    public void BuildArgs_Check_PutsConfigAfterFixedCheck()
    {
        CommandDef check = CommandCatalog.Find("check")!;
        string[] args = ArgAssembler.BuildArgs(check, ["config/game.json"]);
        Assert.Equal(["--check", "--config", "config/game.json"], args);
        Assert.True(Cli.Parse(args).CheckOnly);
        Assert.Equal("config/game.json", Cli.Parse(args).ConfigPath);
    }

    [Fact]
    public void BuildArgs_Window_IncludesArm()
    {
        CommandDef window = CommandCatalog.Find("window")!;
        string[] args = ArgAssembler.BuildArgs(window,
            ["config/game.ir.json", "游戏", "20", "start", "y", ""]);
        Assert.Equal(["--config", "config/game.ir.json", "--window", "游戏",
            "--ticks", "20", "--loop", "start", "--arm"], args);
    }

    [Fact]
    public void BuildArgs_Capture_EmptyTitleStopsBeforeTicks()
    {
        CommandDef capture = CommandCatalog.Find("capture")!;
        string[] args = ArgAssembler.BuildArgs(capture, ["", "20"]);
        Assert.Equal(["--capture"], args);
        Assert.True(Cli.Parse(args).ListWindows);
    }

    [Fact]
    public void BuildArgs_Capture_WithTitleKeepsTicks()
    {
        CommandDef capture = CommandCatalog.Find("capture")!;
        string[] args = ArgAssembler.BuildArgs(capture, ["游戏", "20"]);
        Assert.Equal(["--capture", "游戏", "--ticks", "20"], args);
        CliOptions parsed = Cli.Parse(args);
        Assert.Equal("游戏", parsed.CaptureWindow);
        Assert.Equal(20, parsed.Ticks);
    }

    [Fact]
    public void BuildArgs_FixedOnly_NoParams()
    {
        foreach (string name in new[] { "list", "deps", "windows", "help" })
        {
            CommandDef command = CommandCatalog.Find(name)!;
            Assert.Empty(command.Params);
            Assert.Single(ArgAssembler.BuildArgs(command, []));
        }
    }

    [Fact]
    public void FormatCommand_QuotesOnlyWhenWhitespace()
    {
        Assert.Equal("aga --init tutorial", "aga " + ArgAssembler.FormatCommand(["--init", "tutorial"]));
        string line = ArgAssembler.FormatCommand(["--nominate", "完成新手教程"]);
        Assert.Equal("--nominate 完成新手教程", line);
        Assert.Equal("\"两 段\"", ArgAssembler.FormatCommand(["两 段"]));
    }

    [Fact]
    public void BuildScript_HasHeaderAndOneLinePerCommand()
    {
        string script = ArgAssembler.BuildScript(["aga --list", "aga --capture \"我的 游戏\""]);
        Assert.Contains("@echo off", script);
        Assert.Contains("chcp 65001", script);
        Assert.Contains("aga --list", script);
        Assert.Contains("aga --capture \"我的 游戏\"", script);
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData("Y", true)]
    [InlineData("1", true)]
    [InlineData("yes", true)]
    [InlineData("是", true)]
    [InlineData("n", false)]
    [InlineData("", false)]
    [InlineData("maybe", false)]
    public void IsYes_RecognizesAffirmative(string answer, bool expected)
    {
        Assert.Equal(expected, ArgAssembler.IsYes(answer));
    }

    [Fact]
    public void Init_TemplateParam_UsesChoice()
    {
        ParamDef template = CommandCatalog.Find("init")!
            .Params.Single(p => p.Flag == CliFlags.Template);
        Assert.Equal(ChoiceKind.Template, template.Choice);
        Assert.Equal("template.json", template.Default);
    }

    [Theory]
    [InlineData("", "template.json")]
    [InlineData("1", "game.alpha.json")]
    [InlineData("2", "template.json")]
    [InlineData("template.json", "template.json")]
    [InlineData("game.alpha.json", "game.alpha.json")]
    public void ResolveChoice_AcceptsIndexNameAndDefault(string answer, string expected)
    {
        string[] choices = ["game.alpha.json", "template.json"];
        Assert.Equal(expected, ArgAssembler.ResolveChoice(answer, choices, "template.json"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3")]
    [InlineData("Asphalt")]
    [InlineData("nope.json")]
    public void ResolveChoice_RejectsOutOfRangeAndUnknown(string answer)
    {
        string[] choices = ["game.alpha.json", "template.json"];
        Assert.Null(ArgAssembler.ResolveChoice(answer, choices, "template.json"));
    }

    [Theory]
    [InlineData("config/game.other.json", "config/game.other.json")]
    [InlineData("game.other", "game.other")]
    [InlineData("1", "game.alpha.json")]
    public void ResolveChoice_AllowLiteralFallsBackToInput(string answer, string expected)
    {
        string[] choices = ["game.alpha.json", "template.json"];
        Assert.Equal(expected, ArgAssembler.ResolveChoice(answer, choices, "", allowLiteral: true));
    }

    [Theory]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("99")]
    public void ResolveChoice_NumericOutOfRange_NeverLiteral(string answer)
    {
        string[] choices = ["game.alpha.json"];
        Assert.Null(ArgAssembler.ResolveChoice(answer, choices, "", allowLiteral: true));
    }

    [Fact]
    public void Init_TemplateStaysStrict()
    {
        ParamDef template = CommandCatalog.Find("init")!
            .Params.Single(p => p.Flag == CliFlags.Template);
        Assert.Equal(ChoiceKind.Template, template.Choice);

        string? resolved = ArgAssembler.ResolveChoice("Asphalt", ["template.json"], "", allowLiteral: false);
        Assert.Null(resolved);
    }

    [Fact]
    public void Catalog_PathParams_UseChoice()
    {
        Assert.Equal(ChoiceKind.GameConfig, Param(CommandCatalog.Find("compile-ir")!, CliFlags.CompileIr).Choice);
        Assert.Equal(ChoiceKind.Plan, Param(CommandCatalog.Find("compile-ir")!, CliFlags.Plan).Choice);
        Assert.Equal(ChoiceKind.AnyConfig, Param(CommandCatalog.Find("check")!, CliFlags.Config).Choice);
        Assert.Equal(ChoiceKind.AnyConfig, Param(CommandCatalog.Find("episode")!, CliFlags.Config).Choice);
        Assert.Equal(ChoiceKind.IrConfig, Param(CommandCatalog.Find("window")!, CliFlags.Config).Choice);
        Assert.Equal(ChoiceKind.IrConfig, Param(CommandCatalog.Find("observe")!, CliFlags.Config).Choice);
        Assert.Equal(ChoiceKind.Bitmap, Param(CommandCatalog.Find("pick")!, CliFlags.Pick).Choice);
    }

    [Fact]
    public void Catalog_DefaultValues_AreConservative()
    {
        Assert.Equal("8", Param(CommandCatalog.Find("episode")!, CliFlags.Ticks).Default);
        Assert.Equal("8", Param(CommandCatalog.Find("window")!, CliFlags.Ticks).Default);
        Assert.Equal("8", Param(CommandCatalog.Find("capture")!, CliFlags.Ticks).Default);
        Assert.Equal("models", Param(CommandCatalog.Find("nominate")!, CliFlags.ModelDir).Default);
        Assert.Equal("18081", Param(CommandCatalog.Find("nominate")!, CliFlags.Port).Default);
        Assert.Equal("20", Param(CommandCatalog.Find("pick")!, CliFlags.Radius).Default);
    }

    [Fact]
    public void CandidateSource_ListsGameConfigsByKind()
    {
        string root = Path.Combine(Path.GetTempPath(), "aga-cand-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        Directory.CreateDirectory(Path.Combine(root, "build"));
        try
        {
            foreach (string name in new[] { "game.alpha.json", "game.alpha.ir.json", "template.json" })
            {
                File.WriteAllText(Path.Combine(root, "config", name), "{}");
            }

            File.WriteAllText(Path.Combine(root, "build", "plan.json"), "{}");

            Assert.Equal([Path.Combine("config", "game.alpha.json")],
                CandidateSource.List(ChoiceKind.GameConfig, root, root));
            Assert.Equal([Path.Combine("config", "game.alpha.ir.json")],
                CandidateSource.List(ChoiceKind.IrConfig, root, root));
            Assert.Equal([Path.Combine("config", "game.alpha.ir.json"), Path.Combine("config", "game.alpha.json")],
                CandidateSource.List(ChoiceKind.AnyConfig, root, root));
            Assert.Equal([Path.Combine("build", "plan.json")],
                CandidateSource.List(ChoiceKind.Plan, root, root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ParamDef Param(CommandDef command, string flag) =>
        command.Params.Single(p => p.Flag == flag);

    [Fact]
    public void Interactive_UsesNominateWizard()
    {
        Assert.Equal("nominate", CommandCatalog.Find(InteractiveShell.CommandName)?.Name);
    }

    [Fact]
    public void Catalog_Nominate_HasBaseConfigAndForce()
    {
        CommandDef nominate = CommandCatalog.Find("nominate")!;
        ParamDef config = Param(nominate, CliFlags.Config);
        Assert.Equal(ChoiceKind.AnyConfig, config.Choice);
        Assert.False(config.Required);
        Assert.True(config.Confirm);
        Assert.True(Param(nominate, CliFlags.Force).IsSwitch);
    }

    [Fact]
    public void PlanExport_NonAsciiLongText_GoesToSidecar()
    {
        CommandDef nominate = CommandCatalog.Find("nominate")!;
        List<SessionCommand> history =
        [
            new(nominate, ["去多人联赛点击做好准备", "asphalt", "", "models", "18081", ""])
        ];

        ExportPlan plan = ArgAssembler.PlanExport(history);

        string line = Assert.Single(plan.Lines);
        Assert.DoesNotContain("去", line);
        Assert.Contains("@build/args/s1_nominate.txt", line);
        SidecarFile file = Assert.Single(plan.Files);
        Assert.Equal("去多人联赛点击做好准备", file.Text);
    }

    [Fact]
    public void PlanExport_AsciiOnly_NoSidecar()
    {
        CommandDef nominate = CommandCatalog.Find("nominate")!;
        List<SessionCommand> history =
        [
            new(nominate, ["go multiplayer", "", "", "models", "18081", ""])
        ];

        ExportPlan plan = ArgAssembler.PlanExport(history);

        Assert.Empty(plan.Files);
        Assert.Contains("go multiplayer", Assert.Single(plan.Lines));
    }

    // 目标/游戏标识/窗口必填，其余走默认值
    [Fact]
    public void Catalog_Record_RequiresGoalGameIdAndWindow()
    {
        CommandDef record = CommandCatalog.Find("record")!;

        Assert.True(Param(record, CliFlags.Record).Required);
        Assert.True(Param(record, CliFlags.Record).LongText);
        Assert.True(Param(record, CliFlags.GameId).Required);
        Assert.True(Param(record, CliFlags.RecordWindow).Required);
        Assert.Equal("models", Param(record, CliFlags.ModelDir).Default);
    }

    [Fact]
    public void Cli_Record_ParsesGoalAndWindow()
    {
        CliOptions options = Cli.Parse(["--record", "点击做好准备", "--record-window", "Asphalt"]);

        Assert.Equal("点击做好准备", options.RecordGoal);
        Assert.Equal("Asphalt", options.RecordWindow);
    }
}
