using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
using Handlers = AutoGameAssistant.Core.Handlers;

namespace AutoGameAssistant.Tests;

public class ServoActionTests
{
    [Fact]
    public void Decide_ServoSignal_ProducesDirection()
    {
        GameConfig config = Config(ServoLoop("nitro", "look"));
        ObservedElement[] elements = [Sentinel("nitro", 0.75, 0.25)];

        Decision? decision = Handlers.Evaluate.Decide(
            config, [new Observation("focus", "1", State.Success)], "a", 0, elements);

        Assert.NotNull(decision!.Action);
        Assert.Equal("look", decision.Action!.Value.Verb);
        Assert.Equal(0.5, decision.Action.Value.Dx, 4);
        Assert.Equal(-0.5, decision.Action.Value.Dy, 4);
    }

    [Fact]
    public void Decide_ServoInsideDeadzone_EmitsNoAction()
    {
        GameConfig config = Config(ServoLoop("nitro", "look"));
        ObservedElement[] elements = [Sentinel("nitro", 0.51, 0.5)];

        Decision? decision = Handlers.Evaluate.Decide(
            config, [new Observation("focus", "1", State.Success)], "a", 0, elements);

        Assert.NotNull(decision);
        Assert.Null(decision!.Action);
        Assert.Equal(Decision.SameLoop, decision.Next);
    }

    [Fact]
    public void Decide_ServoSignalMissing_Suspends()
    {
        GameConfig config = Config(ServoLoop("nitro", "look"));
        ObservedElement[] elements =
        [new ObservedElement("nitro", SemanticKind.Bar, "", new ElementBox(0, 0, 1, 1), "", "", State.Absent, "absent")];

        Decision? decision = Handlers.Evaluate.Decide(
            config, [new Observation("focus", "1", State.Success)], "a", 0, elements);

        Assert.NotNull(decision);
        Assert.Null(decision!.Action);
        Assert.Equal(Decision.Suspend, decision.Next);
        Assert.Equal(FailureCodes.ServoUnavailable, decision.Reason);
    }

    [Fact]
    public void Validate_RejectsUnknownServoSignal()
    {
        GameConfig config = Config(ServoLoop("no_such_element", "look"));

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("伺服信号"));
    }

    private static ObservedElement Sentinel(string id, double cx, double cy) =>
        new(id, SemanticKind.Bar, "", new ElementBox(0.4, 0.1, 0.2, 0.2), "roi", "", State.Success, "sentinel")
        {
            CentroidX = cx,
            CentroidY = cy
        };

    private static LoopDef ServoLoop(string signal, string verb) => new()
    {
        Id = "a",
        Until = new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" },
        Branches =
        [
            new BranchDef
            {
                When = "go",
                Guard = new Predicate { Op = PredicateOp.SignalPresent, Source = "focus" },
                Do = verb,
                ServoSignal = signal,
                Next = Decision.SameLoop
            },
            new BranchDef { When = "else", Next = Decision.SameLoop }
        ]
    };

    private static GameConfig Config(params LoopDef[] loops) => new()
    {
        Meta = new ConfigMeta
        {
            GameId = "urn:autogame:game:t",
            GameName = "t",
            Namespace = ["urn:autogame:generic", "urn:autogame:game:t"]
        },
        Loop = [.. loops],
        Action = new ActionIr
        {
            Verbs = [new VerbDef { Id = "confirm" }, new VerbDef { Id = "move_vec" }, new VerbDef { Id = "look" }],
            Atomic = new AtomicActionDef
            {
                AssertAfter = [new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" }]
            }
        },
        FailurePolicy = new FailurePolicy { ErrorCodes = ["capture_lost"] }
    };
}
