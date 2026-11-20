using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

public class TemplateRecoveryTests
{
    private static string OutputPath() =>
        Path.Combine(Path.GetTempPath(), "aga-recover-" + Guid.NewGuid().ToString("N"),
            "template.generated.json");

    private static GameConfig Template()
    {
        string path = FindTemplate();
        LoadResult load = ConfigLoader.Load(path);
        Assert.True(load.Success, string.Join("; ", load.Errors));
        return load.Config!;
    }

    private static string FindTemplate()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", ConfigInitializer.TemplateName);
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"找不到 {ConfigInitializer.TemplateName}");
    }

    private static GameConfig Ir() => new()
    {
        Meta = new ConfigMeta
        {
            GameId = "urn:autogame:game:demo",
            GameName = "demo",
            Namespace = ["urn:autogame:generic", "urn:autogame:game:demo"]
        },
        SemanticTable =
        [
            new SemanticElement
            {
                Id = "primary_button",
                Label = "主按钮",
                Kind = SemanticKind.Text,
                When = new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Source = "career_button",
                    Text = "生涯模式"
                },
                State = State.Success,
                Origin = ConfigOrigin.ModelGenerated
            },
            new SemanticElement
            {
                Id = "flash_on",
                Label = "闪光",
                Kind = SemanticKind.Flash,
                When = new Predicate { Op = PredicateOp.Sentinel, Source = "flash" }
            }
        ],
        CoordinateTable = new CoordinateTable
        {
            Rois = [new RoiDef { Id = "career_button", Pct = [0.74, 0.545, 0.14, 0.06] }],
            Sentinels =
            [
                new SentinelDef
                {
                    Id = "flash",
                    RoiRef = "career_button",
                    HsvMin = [0.1, 0.8, 0.8],
                    HsvMax = [0.2, 1, 1]
                }
            ]
        },
        Action = new ActionIr
        {
            Verbs = [new VerbDef { Id = "confirm" }, new VerbDef { Id = "move_vec" }],
            Actions =
            [
                new NamedActionDef
                {
                    Id = "enter_mode",
                    Verb = "confirm",
                    ClickTarget = "primary_button"
                }
            ]
        },
        Loop =
        [
            new LoopDef
            {
                Id = "enter",
                Until = new Predicate { Op = PredicateOp.SignalAbsent, Source = "primary_button" },
                Branches =
                [
                    new BranchDef
                    {
                        When = "see_career",
                        Guard = new Predicate
                        {
                            Op = PredicateOp.OcrContains,
                            Source = "career_button",
                            Text = "进行生涯模式"
                        },
                        Do = "confirm",
                        ClickTarget = "primary_button",
                        Expect =
                        [
                            new Predicate
                            {
                                Op = PredicateOp.OcrContains,
                                Source = "career_button",
                                Text = "保证解锁"
                            }
                        ],
                        Next = "same_loop"
                    },
                    new BranchDef { When = "else", Do = "move_vec", Next = "same_loop" }
                ]
            }
        ]
    };

    [Fact]
    public void Recover_KeepsTextAnchors_ClearsCoordinates()
    {
        RecoveryResult result = TemplateRecovery.Recover(
            Ir(), Template(), null, OutputPath(), force: false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        GameConfig config = result.Config!;
        SemanticElement element = Assert.Single(config.SemanticTable);
        Assert.Equal("primary_button", element.Id);
        Assert.Equal("", element.When!.Source);
        Assert.Equal("生涯模式", element.When.Text);
        Assert.Equal(ExperienceStatus.Hypothesis, element.Status);
        Assert.Equal(ConfigOrigin.ModelGenerated, element.Origin);

        Assert.Empty(config.CoordinateTable.Rois);
        Assert.Empty(config.CoordinateTable.Sentinels);

        LoopDef loop = Assert.Single(config.Loop);
        Assert.Equal("enter", loop.Id);
        Assert.Equal("primary_button", loop.Until!.Source);
        BranchDef branch = loop.Branches[0];
        Assert.Equal(PredicateOp.OcrContains, branch.Guard!.Op);
        Assert.Equal("", branch.Guard.Source);
        Assert.Equal("进行生涯模式", branch.Guard.Text);
        Assert.Equal("", branch.Expect[0].Source);
        Assert.Equal("primary_button", branch.ClickTarget);
        Assert.Contains(result.Notes, note => note.Contains("flash_on"));
    }

    [Fact]
    public void Recover_WritesLoadableFile()
    {
        string path = OutputPath();

        RecoveryResult result = TemplateRecovery.Recover(Ir(), Template(), null, path, force: false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        LoadResult load = ConfigLoader.Load(path);
        Assert.True(load.Success, string.Join("; ", load.Errors));
        Assert.Empty(ConfigValidator.Validate(load.Config!));
        Assert.Single(load.Config!.Loop);
    }

    [Fact]
    public void Recover_DropsSentinelOnlyLoop_AndRepairsLink()
    {
        GameConfig ir = Ir();
        ir.Loop =
        [
            new LoopDef
            {
                Id = "first",
                Branches =
                [
                    new BranchDef
                    {
                        When = "see_career",
                        Guard = new Predicate
                        {
                            Op = PredicateOp.OcrContains,
                            Source = "career_button",
                            Text = "生涯模式"
                        },
                        Do = "confirm",
                        Next = "second"
                    },
                    new BranchDef { When = "else", Do = "move_vec", Next = "same_loop" }
                ]
            },
            new LoopDef
            {
                Id = "second",
                Branches =
                [
                    new BranchDef
                    {
                        When = "flash",
                        Guard = new Predicate { Op = PredicateOp.Sentinel, Source = "flash" },
                        Do = "confirm",
                        Next = "same_loop"
                    },
                    new BranchDef { When = "else", Do = "move_vec", Next = "same_loop" }
                ]
            }
        ];

        RecoveryResult result = TemplateRecovery.Recover(ir, Template(), null, OutputPath(), force: false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        LoopDef loop = Assert.Single(result.Config!.Loop);
        Assert.Equal("first", loop.Id);
        Assert.Equal("exit", loop.Branches[0].Next);
        Assert.Contains(result.Notes, note => note.Contains("second"));
    }

    [Fact]
    public void Recover_InlinesNamedAction()
    {
        GameConfig ir = Ir();
        ir.Loop[0].Branches =
        [
            new BranchDef
            {
                When = "enter",
                Guard = new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Text = "生涯模式"
                },
                Do = "enter_mode",
                Next = "same_loop"
            },
            new BranchDef { When = "else", Next = "same_loop" }
        ];

        RecoveryResult result = TemplateRecovery.Recover(ir, Template(), null, OutputPath(), force: false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        BranchDef branch = result.Config!.Loop[0].Branches[0];
        Assert.Equal("confirm", branch.Do);
        Assert.Equal("primary_button", branch.ClickTarget);
    }

    [Fact]
    public void Recover_ClearsLostClickTarget()
    {
        GameConfig ir = Ir();
        ir.SemanticTable = [ir.SemanticTable[0]];
        ir.Loop[0].Branches[0].ClickTarget = "flash_on";

        RecoveryResult result = TemplateRecovery.Recover(ir, Template(), null, OutputPath(), force: false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("", result.Config!.Loop[0].Branches[0].ClickTarget);
        Assert.Contains(result.Notes, note => note.Contains("flash_on"));
    }

    [Fact]
    public void Recover_RefusesOverwriteWithoutForce()
    {
        string path = OutputPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");

        RecoveryResult result = TemplateRecovery.Recover(Ir(), Template(), null, path, force: false);

        Assert.False(result.Success);
        Assert.Contains("--force", string.Join("; ", result.Errors));
        Assert.Equal("{}", File.ReadAllText(path));
    }

    [Fact]
    public void Recover_CarriesTemplateSchemaNotes()
    {
        const string notes = "{\"_readme\":\"模板说明\"}";

        RecoveryResult result = TemplateRecovery.Recover(
            Ir(), Template(), notes, OutputPath(), force: false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        JsonElement schema = result.Config!.Extra!["_schema_notes"];
        Assert.Equal("模板说明", schema.GetProperty("_readme").GetString());
        Assert.Equal("urn:autogame:game:demo", schema.GetProperty("_recovered_from").GetString());
    }

    [Fact]
    public void Cli_ParsesRecoverTemplate()
    {
        CliOptions options = Cli.Parse([CliFlags.RecoverTemplate, "game.demo.ir.json"]);

        Assert.Equal("game.demo.ir.json", options.RecoverTemplate);
    }
}
