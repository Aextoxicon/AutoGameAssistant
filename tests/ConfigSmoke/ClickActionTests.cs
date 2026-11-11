using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
using Handlers = AutoGameAssistant.Core.Handlers;

namespace AutoGameAssistant.Tests;

// 坐标取元素框中心，元素没识别出来就不点
public class ClickActionTests
{
    private static readonly IntPtr Target = 0x1234;

    [Fact]
    public void Decide_ClickTarget_UsesBoxCenter()
    {
        GameConfig config = Config(ClickLoop("btn"));
        ObservedElement[] elements = [Element("btn", 0.20, 0.40, 0.10, 0.20, State.Success)];

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0, elements);

        Assert.NotNull(decision!.Action);
        Assert.True(decision.Action!.Value.IsClick);
        Assert.Equal(0.25, decision.Action.Value.ClickX!.Value, 4);
        Assert.Equal(0.50, decision.Action.Value.ClickY!.Value, 4);
    }

    [Fact]
    public void Decide_ClickTargetAbsent_SuspendsInsteadOfBlindClick()
    {
        GameConfig config = Config(ClickLoop("btn"));
        ObservedElement[] elements = [Element("btn", 0.20, 0.40, 0.10, 0.20, State.Absent)];

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0, elements);

        Assert.Null(decision!.Action);
        Assert.Equal(Decision.Suspend, decision.Next);
        Assert.Equal(FailureCodes.ClickTargetAbsent, decision.Reason);
    }

    [Fact]
    public void Decide_ClickTargetMissing_SuspendsInsteadOfBlindClick()
    {
        GameConfig config = Config(ClickLoop("btn"));

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0, null);

        Assert.Null(decision!.Action);
        Assert.Equal(Decision.Suspend, decision.Next);
        Assert.Equal(FailureCodes.ClickTargetAbsent, decision.Reason);
    }

    [Fact]
    public void Decide_NoClickTarget_HasNoCoordinates()
    {
        GameConfig config = Config(ElseLoop("confirm"));

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("focus")], "a", 0);

        Assert.NotNull(decision!.Action);
        Assert.False(decision.Action!.Value.IsClick);
        Assert.Null(decision.Action.Value.ClickX);
    }

    [Fact]
    public void Emit_Click_UsesConvertedScreenPoint()
    {
        var injector = new ClickInjector();
        var probe = new ClickProbe { ScreenX = 640, ScreenY = 360 };
        var sink = new SendInputActionSink(Target, KeyMap, injector, probe);

        bool sent = sink.Emit(new ActionIntent("click", 0, 1, 0.5, 0.5));

        Assert.True(sent);
        Assert.Equal((640, 360), injector.LastClick);
        Assert.Equal((0.5, 0.5), probe.LastPct);
    }

    [Fact]
    public void Emit_Click_OutOfClient_Refuses()
    {
        var injector = new ClickInjector();
        var probe = new ClickProbe { AllowPoint = false };
        var sink = new SendInputActionSink(Target, KeyMap, injector, probe);

        bool sent = sink.Emit(new ActionIntent("click", 0, 1, 0.5, 0.5));

        Assert.False(sent);
        Assert.Equal("click_out_of_client", sink.LastRefusal);
        Assert.Null(injector.LastClick);
    }

    [Fact]
    public void Emit_Click_RequiresForeground()
    {
        var injector = new ClickInjector();
        var probe = new ClickProbe { Foreground = false };
        var sink = new SendInputActionSink(Target, KeyMap, injector, probe);

        bool sent = sink.Emit(new ActionIntent("click", 0, 1, 0.5, 0.5));

        Assert.False(sent);
        Assert.Equal("not_foreground", sink.LastRefusal);
    }

    [Fact]
    public void Emit_Click_InjectorRefusal_ReportsNoAck()
    {
        var injector = new ClickInjector { Accept = false };
        var probe = new ClickProbe();
        var sink = new SendInputActionSink(Target, KeyMap, injector, probe);

        Assert.False(sink.Emit(new ActionIntent("click", 0, 1, 0.5, 0.5)));
        Assert.Equal("input_no_ack", sink.LastRefusal);
    }

    [Fact]
    public void Validate_RejectsUnknownClickTarget()
    {
        LoopDef loop = ClickLoop("no_such_element");
        GameConfig config = Config(loop);

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("点击目标"));
    }

    [Fact]
    public void Validate_AcceptsDeclaredClickTarget()
    {
        GameConfig config = Config(ClickLoop("btn"));
        config.SemanticTable.Add(new SemanticElement
        {
            Id = "btn",
            Kind = SemanticKind.Button,
            When = new Predicate { Op = PredicateOp.SignalPresent, Source = "focus" }
        });

        Assert.Empty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void Replay_ReproducesClickFromTraceBox()
    {
        GameConfig config = Config(ClickLoop("btn"));
        TraceEvent traceEvent = new()
        {
            Tick = 0,
            LoopId = "a",
            Kind = EventKind.Branch,
            Action = "confirm",
            Sent = true,
            Signals =
            [
                new TracedSignal
                {
                    SignalId = "btn", Value = "按钮", Tri = State.Success,
                    Box = [0.20, 0.40, 0.10, 0.20]
                },
                new TracedSignal { SignalId = "focus", Value = "1", Tri = State.Success }
            ]
        };

        // 回放靠trace里的Box重建元素表
        Assert.True(TextReplay.Verify(config, [traceEvent], [new ActionIntent("confirm", 80, 1, 0.25, 0.50)]));
    }

    [Fact]
    public void Replay_WithoutBoxInTrace_FailsToReproduceClick()
    {
        GameConfig config = Config(ClickLoop("btn"));
        TraceEvent traceEvent = new()
        {
            Tick = 0,
            LoopId = "a",
            Kind = EventKind.Branch,
            Action = "confirm",
            Sent = true,
            Signals = [new TracedSignal { SignalId = "focus", Value = "1", Tri = State.Success }]
        };

        Assert.False(TextReplay.Verify(config, [traceEvent], [new ActionIntent("confirm", 80, 1, 0.25, 0.50)]));
    }

    private static readonly Dictionary<string, string> KeyMap = new(StringComparer.Ordinal)
    {
        ["confirm"] = "E"
    };

    private static Observation Seen(string id) => new(id, "1", State.Success);

    private static ObservedElement Element(
        string id, double x, double y, double w, double h, State state) =>
        new(id, SemanticKind.Button, "按钮", new ElementBox(x, y, w, h), "roi", "", state, "ocr");

    private static LoopDef ClickLoop(string target) => new()
    {
        Id = "a",
        Until = new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" },
        Branches =
        [
            new BranchDef
            {
                When = "go",
                Guard = new Predicate { Op = PredicateOp.SignalPresent, Source = "focus" },
                Do = "confirm",
                ClickTarget = target,
                Next = "same_loop"
            },
            new BranchDef { When = "else", Next = "same_loop" }
        ]
    };

    private static LoopDef ElseLoop(string verb) => new()
    {
        Id = "a",
        Until = new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" },
        Branches = [new BranchDef { When = "else", Do = verb, Next = "same_loop" }]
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
            Verbs = [new VerbDef { Id = "confirm" }, new VerbDef { Id = "move_vec" }],
            Atomic = new AtomicActionDef
            {
                AssertAfter = [new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" }]
            }
        },
        FailurePolicy = new FailurePolicy { ErrorCodes = ["capture_lost"] }
    };

    private sealed class ClickInjector : IKeyInjector
    {
        public bool Accept { get; init; } = true;
        public bool Available => true;
        public (int X, int Y)? LastClick { get; private set; }

        public bool Send(int vk, int holdMs, int burst) => false;

        public bool SendClick(int screenX, int screenY)
        {
            if (!Accept) { return false; }
            LastClick = (screenX, screenY);
            return true;
        }
    }

    private sealed class ClickProbe : IFocusProbe
    {
        public bool Alive { get; init; } = true;
        public bool Foreground { get; init; } = true;
        public bool AllowPoint { get; init; } = true;
        public int ScreenX { get; init; }
        public int ScreenY { get; init; }
        public (double X, double Y) LastPct { get; private set; }

        public bool IsAlive(IntPtr target) => Alive;
        public bool IsForeground(IntPtr target) => Foreground;
        public bool IsHeld(int vk) => false;

        public bool TryClientPoint(
            IntPtr target, double pctX, double pctY, out int screenX, out int screenY)
        {
            LastPct = (pctX, pctY);
            screenX = ScreenX;
            screenY = ScreenY;
            return AllowPoint;
        }
    }
}
