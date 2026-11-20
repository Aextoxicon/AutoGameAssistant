using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

// 测试编译期提名，按提名做减法，产出可执行的第一版IR
public class IrCompilerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "aga-ir-" + Guid.NewGuid().ToString("N"));
    private readonly string _sourcePath;

    public IrCompilerTests()
    {
        Directory.CreateDirectory(_root);
        _sourcePath = Path.Combine(_root, "config", ConfigInitializer.ExampleName);
        Directory.CreateDirectory(Path.GetDirectoryName(_sourcePath)!);
        File.Copy(FindRepoExample(), _sourcePath);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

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

    private GameConfig Source()
    {
        LoadResult load = ConfigLoader.Load(_sourcePath);
        Assert.True(load.Success, string.Join("; ", load.Errors));
        return load.Config!;
    }

    private string Output(string name = "game.sample.ir.json") => Path.Combine(_root, "config", name);

    [Fact]
    public void Compile_TrimsUnselectedElementsAndLinksLoops()
    {
        IrSelection plan = new(
            ["enemy_hp_bar"],
            ["top_strip"],
            ["c3"],
            ["navigate", "combat_react"]);

        CompileResult result = IrCompiler.Compile(Source(), plan, Output(), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        GameConfig config = result.Config!;
        Assert.Single(config.SemanticTable);
        Assert.Single(config.CoordinateTable.Sentinels);
        Assert.Single(config.CoordinateTable.Rois);
        Assert.Equal(2, config.Loop.Count);
        Assert.Equal(["navigate", "combat_react"], config.Loop.Select(x => x.Id));
        Assert.Equal("combat_react", config.Loop[0].Branches[0].Next);
        Assert.Equal("same_loop", config.Loop[0].Branches[1].Next);
        Assert.Empty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void Compile_KeepsBranchDoAndNext_WhenRelinking()
    {
        GameConfig source = Source();
        BranchDef one = source.Loop.First(x => x.Id == "navigate").Branches[0];
        one.Do = "look";
        string before = one.Next;
        IrSelection plan = new([], [], [], ["navigate", "combat_react"]);

        CompileResult result = IrCompiler.Compile(source, plan, Output("do.json"), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        BranchDef branch = result.Config!.Loop[0].Branches[0];
        Assert.Equal("look", branch.Do);
        // 带动作的分支不改去向，跳转拍不动作会把这个动作用掉
        Assert.Equal(before, branch.Next);
    }

    [Fact]
    public void Compile_KeepsBranchExpect_WhenRelinking()
    {
        GameConfig source = Source();
        BranchDef one = source.Loop.First(x => x.Id == "navigate").Branches[0];
        one.Expect = [new Predicate { Op = PredicateOp.DistanceLte, Source = "distance", Value = 3 }];
        IrSelection plan = new([], [], [], ["navigate", "combat_react"]);

        CompileResult result = IrCompiler.Compile(source, plan, Output("expect.json"), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        BranchDef branch = result.Config!.Loop[0].Branches[0];
        Assert.NotNull(branch.Guard);
        Assert.Equal(PredicateOp.DistanceLte, branch.Guard!.Op);
        Assert.Equal("distance", Assert.Single(branch.Expect).Source);
        Assert.Equal("combat_react", branch.Next);
    }

    [Fact]
    public void Compile_AutoKeepsSignalsReferencedByLoops()
    {
        IrSelection plan = new([], [], [], ["combat_react"]);

        CompileResult result = IrCompiler.Compile(Source(), plan, Output("auto.json"), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains(result.Config!.SemanticTable, x => x.Id == "enemy_hp_bar");
        Assert.Empty(ConfigValidator.Validate(result.Config));
    }

    [Fact]
    public void Compile_AutoKeepsRoiReferencedBySentinel()
    {
        IrSelection plan = new([], ["red_alert"], [], ["navigate"]);

        CompileResult result = IrCompiler.Compile(Source(), plan, Output("roi.json"), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains(result.Config!.CoordinateTable.Rois, x => x.Id == "c7");
    }

    [Fact]
    public void Compile_Preserves_AcknowledgedNegativeExpects()
    {
        // 登记保留是编译器自身行为，用本地配置构造，不依赖某个真实游戏的过渡态
        GameConfig config = Source();
        config.NegativeExpectAcknowledged = ["navigate|else|0"];

        IrSelection plan = new([], [], [], ["navigate"]);
        CompileResult result = IrCompiler.Compile(config, plan, Output("preserve.ir.json"), true);
        Assert.True(result.Success, string.Join("; ", result.Errors));

        GameConfig reloaded = AgaJson.ParseConfig(File.ReadAllText(Output("preserve.ir.json")))!;
        Assert.Contains("navigate|else|0", reloaded.NegativeExpectAcknowledged);
    }

    [Fact]
    public void Compile_RejectsUnknownLoop()
    {
        IrSelection plan = new([], [], [], ["no_such_loop"]);

        CompileResult result = IrCompiler.Compile(Source(), plan, Output("bad.json"), false);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("no_such_loop"));
    }

    [Fact]
    public void Compile_RejectsEmptyLoopOrder()
    {
        CompileResult result = IrCompiler.Compile(Source(), IrSelection.Empty, Output("empty.json"), false);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("loops"));
    }

    [Fact]
    public void Compile_RefusesOverwriteUnlessForced()
    {
        IrSelection plan = new([], [], [], ["navigate"]);
        string output = Output("once.json");
        Assert.True(IrCompiler.Compile(Source(), plan, output, false).Success);

        CompileResult blocked = IrCompiler.Compile(Source(), plan, output, false);
        Assert.False(blocked.Success);
        Assert.Contains(blocked.Errors, x => x.Contains("--force"));
        Assert.True(IrCompiler.Compile(Source(), plan, output, true).Success);
    }

    [Fact]
    public void ParsePlan_ReadsAllFourFields()
    {
        const string json = """
            {
              "keep_elements": ["enemy_hp_bar", "red_flash"],
              "keep_sentinels": ["top_strip"],
              "keep_rois": ["c3"],
              "loops": ["navigate", "combat_react"]
            }
            """;

        IrSelection plan = IrCompiler.ParsePlan(json);

        Assert.Equal(["enemy_hp_bar", "red_flash"], plan.KeepElements);
        Assert.Equal(["top_strip"], plan.KeepSentinels);
        Assert.Equal(["c3"], plan.KeepRois);
        Assert.Equal(["navigate", "combat_react"], plan.LoopOrder);
    }

    [Fact]
    public void Compile_WritesLoadableFile()
    {
        IrSelection plan = new(["enemy_hp_bar"], [], [], ["navigate"]);
        CompileResult result = IrCompiler.Compile(Source(), plan, Output(), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        LoadResult load = ConfigLoader.Load(result.Path);
        Assert.True(load.Success, string.Join("; ", load.Errors));
        Assert.Empty(ConfigValidator.Validate(load.Config!));
    }

    private static GameConfig EmptyPool()
    {
        GameConfig config = new()
        {
            Meta = new ConfigMeta
            {
                GameId = "urn:autogame:game:blank",
                GameName = "空池",
                Namespace = ["urn:autogame:generic", "urn:autogame:game:blank"]
            },
            Action = new ActionIr
            {
                Verbs = [new VerbDef { Id = "move_vec" }],
                Atomic = new AtomicActionDef
                {
                    AssertAfter = [new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" }]
                }
            },
            FailurePolicy = new FailurePolicy
            {
                ErrorCodes = ["capture_lost", "ocr_unavailable"]
            }
        };
        return config;
    }

    private static IrSelection AddPlan(
        List<RoiDef>? rois = null,
        List<SentinelDef>? sentinels = null,
        List<SemanticElement>? elements = null,
        List<LoopDef>? loops = null) =>
        new([], [], [], loops?.Select(x => x.Id).ToList() ?? [], rois, sentinels, elements, null, loops);

    private static LoopDef SimpleLoop(string id = "start") => new()
    {
        Id = id,
        Until = new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" },
        Branches = [new BranchDef { When = "else", Do = "move_vec", Next = "same_loop" }]
    };

    [Fact]
    public void Compile_AddsRoiSentinelElementAndLoopFromEmptyPool()
    {
        List<RoiDef> rois = [new() { Id = "menu_roi", Pct = [0.1, 0.1, 0.3, 0.2] }];
        List<SentinelDef> sentinels = [new()
        {
            Id = "menu_color", RoiRef = "menu_roi", HsvMin = [0.1, 0.5, 0.5], HsvMax = [0.2, 1, 1]
        }];
        List<SemanticElement> elements = [new()
        {
            Id = "menu_button", Kind = SemanticKind.Button,
            When = new Predicate { Op = PredicateOp.Sentinel, Source = "menu_color" }
        }];

        CompileResult result = IrCompiler.Compile(
            EmptyPool(), AddPlan(rois, sentinels, elements, [SimpleLoop()]), Output("add.json"), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        GameConfig config = result.Config!;
        Assert.Single(config.CoordinateTable.Rois);
        Assert.Single(config.CoordinateTable.Sentinels);
        Assert.Single(config.SemanticTable);
        Assert.Single(config.Loop);
        Assert.Empty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void Compile_ResetsPlanVerificationState()
    {
        List<SemanticElement> elements = [new()
        {
            Id = "logo", Kind = SemanticKind.Icon,
            When = new Predicate { Op = PredicateOp.OcrContains, Source = "logo_roi", Text = "GAME" },
            Status = ExperienceStatus.Verified, Origin = ConfigOrigin.ModelGenerated,
            PassCount = 99, FailCount = 88
        }];
        List<RoiDef> rois = [new() { Id = "logo_roi", Pct = [0.1, 0.1, 0.2, 0.2] }];
        List<LoopDef> loops = [new()
        {
            Id = "start", Status = ExperienceStatus.Verified,
            Until = new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" },
            Branches = [new BranchDef { When = "else", Next = "exit" }]
        }];

        CompileResult result = IrCompiler.Compile(
            EmptyPool(), AddPlan(rois, null, elements, loops), Output("reset.json"), false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        SemanticElement element = Assert.Single(result.Config!.SemanticTable);
        Assert.Equal(ExperienceStatus.Hypothesis, element.Status);
        Assert.Equal(ConfigOrigin.Human, element.Origin);
        Assert.Equal(0, element.PassCount);
        Assert.Equal(0, element.FailCount);
        Assert.Equal(ExperienceStatus.Hypothesis, Assert.Single(result.Config.Loop).Status);
    }

    [Fact]
    public void Compile_RejectsElementWithUnrunnableWhen()
    {
        List<SemanticElement> elements = [new()
        {
            Id = "bad", Kind = SemanticKind.Text,
            When = new Predicate { Op = PredicateOp.OcrContains, Source = "missing_roi", Text = "X" }
        }];

        CompileResult result = IrCompiler.Compile(
            EmptyPool(), AddPlan(null, null, elements, [SimpleLoop()]), Output("bad-when.json"), false);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("不可执行"));
    }

    [Fact]
    public void Compile_RejectsBadIdAndDuplicate()
    {
        List<RoiDef> rois = [new() { Id = "Bad-ID", Pct = [0.1, 0.1, 0.2, 0.2] }];

        CompileResult result = IrCompiler.Compile(
            EmptyPool(), AddPlan(rois, null, null, [SimpleLoop()]), Output("bad-id.json"), false);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("不合规"));

        List<RoiDef> dup = [new() { Id = "same", Pct = [0.1, 0.1, 0.2, 0.2] }, new() { Id = "same", Pct = [0.2, 0.2, 0.2, 0.2] }];
        CompileResult dupResult = IrCompiler.Compile(
            EmptyPool(), AddPlan(dup, null, null, [SimpleLoop()]), Output("dup-id.json"), false);
        Assert.False(dupResult.Success);
        Assert.Contains(dupResult.Errors, x => x.Contains("冲突或重复"));
    }

    [Fact]
    public void Compile_RejectsLoopBranchToUnknownTarget()
    {
        LoopDef loop = SimpleLoop();
        loop.Branches = [new BranchDef { When = "else", Next = "no_such_loop" }];

        CompileResult result = IrCompiler.Compile(
            EmptyPool(), AddPlan(null, null, null, [loop]), Output("bad-next.json"), false);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("分支目标不存在"));
    }

    [Fact]
    public void ParsePlan_ReadsAllAddFields()
    {
        const string json = """
            {
              "loops": ["start"],
              "add_rois": [{"id":"logo_roi","pct":[0.1,0.1,0.2,0.2]}],
              "add_sentinels": [{"id":"glow","roi_ref":"logo_roi","hsv_min":[0.1,0.5,0.5],"hsv_max":[0.2,1,1]}],
              "add_elements": [{"id":"logo","kind":"Icon","when":{"op":"Sentinel","source":"glow"}}],
              "add_loops": [{"id":"start","until":{"op":"SignalPresent","source":"capture_ok"},"branches":[{"when":"else","next":"exit"}]}]
            }
            """;

        IrSelection plan = IrCompiler.ParsePlan(json);

        Assert.Equal(["start"], plan.LoopOrder);
        Assert.Equal("logo_roi", Assert.Single(plan.AddRois!).Id);
        Assert.Equal("glow", Assert.Single(plan.AddSentinels!).Id);
        Assert.Equal("logo", Assert.Single(plan.AddElements!).Id);
        Assert.Equal("start", Assert.Single(plan.AddLoops!).Id);
    }

    // 网页模型写成"until":""且loops留空时，仍应编出可用IR
    [Fact]
    public void Compile_PlanWithEmptyUntilAndNoLoops_Succeeds()
    {
        GameConfig source = Source();
        IrSelection parsed = IrCompiler.ParsePlan("""
            {
              "add_loops": [{"id":"plain","until":"","branches":[{"when":"else","next":"same_loop"}]}]
            }
            """);
        IrSelection selection = IrCompiler.EnsureLoopOrder(parsed, out bool derived);
        Assert.True(derived);

        selection = selection with
        {
            KeepElements = [.. source.SemanticTable.Select(x => x.Id)],
            KeepSentinels = [.. source.CoordinateTable.Sentinels.Select(x => x.Id)],
            KeepRois = [.. source.CoordinateTable.Rois.Select(x => x.Id)]
        };

        string output = Path.Combine(_root, "config", "plain.ir.json");
        CompileResult result = IrCompiler.Compile(source, selection, output, force: true);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Null(Assert.Single(result.Config!.Loop).Until);
    }
}
