using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
using Handlers = AutoGameAssistant.Core.Handlers;

// 具名动作把verb+点击目标打包，loop按id调用，expect仍留在分支
public class NamedActionTests
{
    private static Observation Seen(string id) => new(id, "1", State.Success);

    private static ObservedElement Element(string id, State state) =>
        new(id, SemanticKind.Button, "按钮", new ElementBox(0.20, 0.40, 0.10, 0.20), "roi", "", state, "ocr");

    private static GameConfig Config(LoopDef loop, params NamedActionDef[] actions) => new()
    {
        Meta = new ConfigMeta
        {
            GameId = "urn:autogame:game:t",
            GameName = "t",
            Namespace = ["urn:autogame:generic", "urn:autogame:game:t"]
        },
        SemanticTable = [new SemanticElement
        {
            Id = "btn", Kind = SemanticKind.Button, When = new Predicate
            {
                Op = PredicateOp.OcrContains, Source = "roi", Text = "go"
            }
        }],
        CoordinateTable = new CoordinateTable
        {
            Rois = [new RoiDef { Id = "roi", Pct = [0, 0, 1, 1] }]
        },
        Loop = [loop],
        Action = new ActionIr
        {
            Verbs = [new VerbDef { Id = "confirm" }, new VerbDef { Id = "move_vec" }],
            Actions = [.. actions],
            Atomic = new AtomicActionDef
            {
                AssertAfter = [new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" }]
            }
        },
        FailurePolicy = new FailurePolicy { ErrorCodes = ["capture_lost"] }
    };

    private static LoopDef Loop(string doId) => new()
    {
        Id = "a",
        Until = new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" },
        Branches = [new BranchDef { When = "else", Do = doId, Next = "same_loop" }]
    };

    [Fact]
    public void Decide_NamedAction_UsesPackagedVerbAndClickTarget()
    {
        GameConfig config = Config(
            Loop("enter"),
            new NamedActionDef { Id = "enter", Verb = "confirm", ClickTarget = "btn" });
        ObservedElement[] elements = [Element("btn", State.Success)];

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0, elements);

        Assert.NotNull(decision!.Action);
        Assert.Equal("confirm", decision.Action!.Value.Verb);
        Assert.True(decision.Action.Value.IsClick);
        Assert.Equal(0.25, decision.Action.Value.ClickX!.Value, 4);
        Assert.Equal(0.50, decision.Action.Value.ClickY!.Value, 4);
    }

    [Fact]
    public void Decide_NamedActionWithoutClick_IsKeyOnly()
    {
        GameConfig config = Config(
            Loop("press"),
            new NamedActionDef { Id = "press", Verb = "confirm" });

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0);

        Assert.NotNull(decision!.Action);
        Assert.Equal("confirm", decision.Action!.Value.Verb);
        Assert.False(decision.Action.Value.IsClick);
    }

    [Fact]
    public void Decide_NamedActionMissingClickTarget_Suspends()
    {
        GameConfig config = Config(
            Loop("enter"),
            new NamedActionDef { Id = "enter", Verb = "confirm", ClickTarget = "btn" });

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0, null);

        Assert.Null(decision!.Action);
        Assert.Equal(Decision.Suspend, decision.Next);
        Assert.Equal(FailureCodes.ClickTargetAbsent, decision.Reason);
    }

    [Fact]
    public void Decide_VerbId_FallsBackToLegacyPath()
    {
        GameConfig config = Config(Loop("confirm"));

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0);

        Assert.NotNull(decision!.Action);
        Assert.Equal("confirm", decision.Action!.Value.Verb);
        Assert.False(decision.Action.Value.IsClick);
    }

    [Fact]
    public void Validate_NamedActionBadVerb_Rejected()
    {
        GameConfig config = Config(
            Loop("enter"),
            new NamedActionDef { Id = "enter", Verb = "no_such_verb" });

        IReadOnlyList<string> errors = ConfigValidator.Validate(config, requireContent: true);

        Assert.Contains(errors, x => x.Contains("verb 未声明"));
    }

    [Fact]
    public void Validate_NamedActionBadClickTarget_Rejected()
    {
        GameConfig config = Config(
            Loop("enter"),
            new NamedActionDef { Id = "enter", Verb = "confirm", ClickTarget = "no_such_btn" });

        IReadOnlyList<string> errors = ConfigValidator.Validate(config, requireContent: true);

        Assert.Contains(errors, x => x.Contains("点击目标未声明"));
    }

    [Fact]
    public void Validate_BranchDoAcceptsNamedActionId()
    {
        GameConfig config = Config(
            Loop("enter"),
            new NamedActionDef { Id = "enter", Verb = "confirm", ClickTarget = "btn" });

        IReadOnlyList<string> errors = ConfigValidator.Validate(config, requireContent: true);

        Assert.DoesNotContain(errors, x => x.Contains("分支动作未声明"));
    }

    [Fact]
    public void Validate_DuplicateNamedActionId_Rejected()
    {
        GameConfig config = Config(
            Loop("enter"),
            new NamedActionDef { Id = "enter", Verb = "confirm" },
            new NamedActionDef { Id = "enter", Verb = "move_vec" });

        IReadOnlyList<string> errors = ConfigValidator.Validate(config, requireContent: true);

        Assert.Contains(errors, x => x.Contains("id 重复"));
    }
}
