using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
using Handlers = AutoGameAssistant.Core.Handlers;

namespace AutoGameAssistant.Tests;

// until出口，拍数上限，按环id决策，跳转，过渡拍，跳转后回放
public class LoopTransitionTests
{
    [Fact]
    public void Decide_UntilHit_ReturnsExit()
    {
        LoopDef loop = Loop("a", until: Signal("done"));

        Decision? decision = Handlers.Evaluate.Decide(Config(loop), [Seen("done")]);

        Assert.NotNull(decision);
        Assert.Null(decision.Action);
        Assert.Equal(Decision.Exit, decision.Next);
    }

    // 没写until的环不检查退出，只按分支决策
    [Fact]
    public void Decide_NullUntil_SkipsExitCheck()
    {
        LoopDef loop = Loop("a", ElseDo("idle"));

        Decision? decision = Handlers.Evaluate.Decide(Config(loop), [Seen("done")], "a");

        Assert.Equal(Decision.SameLoop, decision!.Next);
    }

    [Fact]
    public void Decide_MaxTicksReached_UsesOnTableMiss()
    {
        LoopDef loop = Loop("a");

        Decision? decision = Handlers.Evaluate.Decide(Config(loop), [Seen("go")], "a", ticksInLoop: 600);

        Assert.Equal(Decision.Suspend, decision!.Next);
        Assert.Null(decision.Action);
        Assert.Equal(FailureCodes.MaxTicks, decision.Reason);
    }

    [Fact]
    public void Decide_NoBranchMatched_ReportsTableMiss()
    {
        // 没有else兜底，guard也不成立
        LoopDef loop = Loop("a", new BranchDef
        {
            When = "go", Guard = Signal("go"), Do = "idle", Next = Decision.SameLoop
        });

        Decision? decision = Handlers.Evaluate.Decide(Config(loop), [Absent("go")], "a");

        Assert.Equal(Decision.Suspend, decision!.Next);
        Assert.Equal(FailureCodes.TableMiss, decision.Reason);
    }

    [Fact]
    public void Decide_MissingVerb_ReportsVerbMissing()
    {
        LoopDef loop = Loop("a", new BranchDef
        {
            When = "else", Do = "not_declared", Next = Decision.SameLoop
        });

        Decision? decision = Handlers.Evaluate.Decide(Config(loop), [Seen("go")], "a");

        Assert.Equal(Decision.Suspend, decision!.Next);
        Assert.Equal(FailureCodes.VerbMissing, decision.Reason);
    }

    [Fact]
    public void TickLoop_JumpTargetMissing_ReportsJumpTargetMissing()
    {
        LoopDef loop = Loop("a", new BranchDef { When = "else", Do = "idle", Next = "gone" });
        EpisodeContext context = Context(
            Config(loop), new ScriptedFrames([Seen("go")]), new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 2);

        Assert.Equal(FailureCodes.JumpTargetMissing, result.Failure.StopReason?.Code);
    }

    [Fact]
    public void Decide_SelectsLoopById()
    {
        LoopDef a = Loop("a", ElseDo("idle"));
        LoopDef b = Loop("b", ElseDo("confirm"));
        GameConfig config = Config(a, b);

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("go")], "b");

        Assert.Equal("confirm", decision!.Action!.Value.Verb);
    }

    [Fact]
    public void Decide_NextOtherLoop_ReturnsTargetWithoutAction()
    {
        LoopDef a = Loop(
            "a",
            new BranchDef { When = "go", Guard = Signal("go"), Do = "idle", Next = "b" },
            ElseDo("idle"));
        GameConfig config = Config(a, Loop("b", ElseDo("idle")));

        Decision? decision = Handlers.Evaluate.Decide(config, [Seen("go")], "a");

        Assert.Null(decision!.Action);
        Assert.Equal("b", decision.Next);
        Assert.Equal("go", decision.Branch!.When);
    }

    [Fact]
    public void TickLoop_AssertsOneTickLate()
    {
        GameConfig config = Config(ExpectingLoop());
        var actions = new RecordingActionSink();
        var frames = new ScriptedFrames(
            [Seen("go")],
            [Seen("go"), Seen("done")]);
        EpisodeContext context = Context(config, frames, actions);

        EpisodeResult result = new TickLoop().Run(context, 2);

        // 动作发出那一拍拿到的还是动作前的帧，结果只能下一拍结
        Assert.False(result.Events[0].Asserted);
        Assert.Equal("confirm", result.Events[0].Action);
        Assert.True(result.Events[1].Asserted);
        Assert.Equal(State.Success, result.Events[1].Assert);
        Assert.False(result.Suspended);
    }

    [Fact]
    public void TickLoop_ExpectSeesAbsentElement_IsWarnAndCountsGap()
    {
        GameConfig config = Config(ExpectingLoop());
        var frames = new ScriptedFrames([Seen("go"), Absent("done")]);
        EpisodeContext context = Context(config, frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 2);

        // 元素在表里但没命中，属于看不清，走gap计数而不是硬停
        Assert.Equal(2, result.Ticks);
        Assert.False(result.Suspended);
        Assert.Equal(State.Warn, result.Events[1].Assert);
        Assert.Equal(EventKind.Gap, result.Events[1].Kind);
    }

    [Fact]
    public void TickLoop_NegatedExpectOnTransitionFrame_IsWarnNotFalseSuccess()
    {
        // 转场帧OCR只读到残缺文本，negate的OcrContains本是Success，现在必须降级Warn走gap
        LoopDef loop = Loop(
            "a",
            new BranchDef
            {
                When = "go", Guard = Signal("go"), Do = "confirm", Next = "same_loop",
                Expect = [new Predicate { Op = PredicateOp.OcrContains, Source = "career", Text = "进行生涯模式", Negate = true }]
            },
            ElseDo("idle"));
        GameConfig config = Config(loop);
        // 动作前帧触发动作，动作后帧ROI只识别到残缺文本，expect在下一拍结算看到残缺帧
        var frames = new ScriptedFrames(
            [Seen("go")],
            [new Observation("career_text", "模式", State.Success, "career")]);
        EpisodeContext context = Context(config, frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 2);

        Assert.Equal(2, result.Ticks);
        Assert.False(result.Suspended);
        Assert.Equal(State.Warn, result.Events[1].Assert);
        Assert.Equal(EventKind.Gap, result.Events[1].Kind);
    }

    [Fact]
    public void TickLoop_PositiveExpectStillSucceeds()
    {
        // 目标界面特有信号出现即Success
        GameConfig config = Config(ExpectingLoop());
        var frames = new ScriptedFrames([Seen("go")], [Seen("go"), Seen("done")]);
        EpisodeContext context = Context(config, frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 2);

        Assert.Equal(State.Success, result.Events[1].Assert);
        Assert.False(result.Suspended);
    }

    [Fact]
    public void TickLoop_SignalAbsentExpect_IsWarnNotFalseSuccess()
    {
        // SignalAbsent与negate同属负向证据，元素没读到也不能当验收通过
        LoopDef loop = Loop(
            "a",
            new BranchDef
            {
                When = "go", Guard = Signal("go"), Do = "confirm", Next = "same_loop",
                Expect = [new Predicate { Op = PredicateOp.SignalAbsent, Source = "old_ui" }]
            },
            ElseDo("idle"));
        GameConfig config = Config(loop);
        // 域里有old_ui但本帧Absent，负向证据判出的Success同样降级Warn
        var frames = new ScriptedFrames([Seen("go")], [Absent("old_ui")]);
        EpisodeContext context = Context(config, frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 2);

        Assert.Equal(State.Warn, result.Events[1].Assert);
        Assert.Equal(EventKind.Gap, result.Events[1].Kind);
    }

    [Fact]
    public void TickLoop_DoubleNegativeExpect_TreatedAsPositive()
    {
        // SignalAbsent+negate等于SignalPresent，异或抵消后按正向证据处理
        LoopDef loop = Loop(
            "a",
            new BranchDef
            {
                When = "go", Guard = Signal("go"), Do = "confirm", Next = "same_loop",
                Expect = [new Predicate { Op = PredicateOp.SignalAbsent, Source = "target", Negate = true }]
            },
            ElseDo("idle"));
        GameConfig config = Config(loop);
        var frames = new ScriptedFrames([Seen("go")], [Seen("go"), Seen("target")]);
        EpisodeContext context = Context(config, frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 2);

        Assert.Equal(State.Success, result.Events[1].Assert);
    }

    [Fact]
    public void TickLoop_ExpectUnknownSignal_HardStops()
    {
        LoopDef loop = Loop(
            "a",
            new BranchDef
            {
                When = "go", Guard = Signal("go"), Do = "confirm", Next = "same_loop",
                Expect = [Signal("nope")]
            },
            ElseDo("idle"));
        GameConfig config = Config(loop);
        var frames = new ScriptedFrames([Seen("go")]);
        EpisodeContext context = Context(config, frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 4);

        // 期望引用的信号本帧根本不存在，属配置错，不能当时机未到放过
        Assert.Equal(2, result.Ticks);
        Assert.True(result.Suspended);
        Assert.Equal(State.Fail, result.Events[^1].Assert);
        Assert.Equal("expect_unverifiable", result.Events[^1].Reason);
    }

    [Fact]
    public void TickLoop_Transition_SettlesBeforeActingInNewLoop()
    {
        LoopDef a = Loop(
            "a",
            new BranchDef { When = "go", Guard = Signal("go"), Do = "idle", Next = "b" },
            ElseDo("idle"));
        LoopDef b = Loop("b", ElseDo("confirm"));
        b.EnterSettleTicks = 1;
        var frames = new ScriptedFrames([Seen("go")]);
        EpisodeContext context = Context(Config(a, b), frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 3);

        Assert.Equal("a", result.Events[0].LoopId);
        Assert.Equal(EventKind.State, result.Events[0].Kind);
        Assert.Equal("loop:b", result.Events[0].Reason);
        Assert.Equal("", result.Events[0].Action);

        // 过渡拍不决策，否则过场画面会被当成本环证据
        Assert.Equal("b", result.Events[1].LoopId);
        Assert.Equal("settle", result.Events[1].Reason);
        Assert.Equal("", result.Events[1].Action);

        Assert.Equal("b", result.Events[2].LoopId);
        Assert.Equal("confirm", result.Events[2].Action);
    }

    [Fact]
    public void TickLoop_UntilHit_EndsWithoutSuspend()
    {
        LoopDef loop = Loop("a", until: Signal("done"));
        var frames = new ScriptedFrames([Seen("done")]);
        EpisodeContext context = Context(Config(loop), frames, new RecordingActionSink());

        EpisodeResult result = new TickLoop().Run(context, 5);

        Assert.Equal(1, result.Ticks);
        Assert.False(result.Suspended);
        Assert.Equal(EventKind.Episode, result.Events[0].Kind);
        Assert.Equal(Decision.Exit, result.Events[0].Reason);
    }

    [Fact]
    public void TextReplay_MatchesAcrossTransition()
    {
        LoopDef a = Loop(
            "a",
            new BranchDef { When = "go", Guard = Signal("go"), Do = "idle", Next = "b" },
            ElseDo("idle"));
        LoopDef b = Loop("b", ElseDo("confirm"));
        b.EnterSettleTicks = 1;
        GameConfig config = Config(a, b);
        var actions = new RecordingActionSink();
        var frames = new ScriptedFrames([Seen("go")]);
        EpisodeContext context = Context(config, frames, actions);

        EpisodeResult result = new TickLoop().Run(context, 3);

        Assert.True(TextReplay.Verify(config, result.Events, actions.Recorded));
    }

    [Fact]
    public void TextReplay_MatchesWhenOutletRefuses()
    {
        GameConfig config = Config(Loop("a", ElseDo("confirm")));
        var actions = new RefusingSink();
        var frames = new ScriptedFrames([Seen("go")]);
        EpisodeContext context = Context(config, frames, actions);

        EpisodeResult result = new TickLoop().Run(context, 2);

        Assert.Equal(0, result.Actions);
        Assert.False(result.Events[0].Sent);
        Assert.Equal("not_foreground", result.Events[0].Reason);
        Assert.Equal(EventKind.Assert, result.Events[1].Kind);
        Assert.True(TextReplay.Verify(config, result.Events, []));
    }

    private static LoopDef ExpectingLoop() => Loop(
        "a",
        new BranchDef
        {
            When = "go", Guard = Signal("go"), Do = "confirm", Next = "same_loop",
            Expect = [Signal("done")]
        },
        ElseDo("idle"));

    private static LoopDef Loop(string id, params BranchDef[] branches) => new()
    {
        Id = id,
        Status = ExperienceStatus.Verified,
        Branches = [.. branches]
    };

    private static LoopDef Loop(string id, Predicate until) => new()
    {
        Id = id,
        Status = ExperienceStatus.Verified,
        Until = until,
        Branches = [ElseDo("idle")]
    };

    private static BranchDef ElseDo(string verb) => new()
    {
        When = "else", Do = verb, Next = Decision.SameLoop
    };

    private static Predicate Signal(string source) => new()
    {
        Op = PredicateOp.SignalPresent, Source = source
    };

    private static Observation Seen(string id) => new(id, "1", State.Success);

    private static Observation Absent(string id) => new(id, "", State.Absent);

    private static GameConfig Config(params LoopDef[] loops) => new()
    {
        Loop = [.. loops],
        Action = new ActionIr
        {
            KeyIntervalMs = 0,
            CooldownMs = 0,
            CooldownJitterMs = 0,
            // 这些用例验的是断言失败即停，显式关掉自救
            OnAssertFail = new FailActionDef { Immediate = FailActionDef.SuspendNow },
            Verbs =
            [
                new VerbDef { Id = "idle" },
                new VerbDef { Id = "confirm" },
                new VerbDef { Id = "move_vec" }
            ]
        }
    };

    private static EpisodeContext Context(
        GameConfig config, IFrameSource frames, IActionSink actions) => new()
        {
            Config = config,
            Manifest = new BuildManifest(),
            Frames = frames,
            Detectors = new NullDetectorChain(),
            Actions = actions
        };

    // 模拟出口拒绝（未在前台等），决策出了动作但一个都没发出去
    private sealed class RefusingSink : IActionSink
    {
        public string Id => "refusing";
        public bool Available => true;
        public string LastRefusal => "not_foreground";

        public bool Emit(ActionIntent action) => false;
    }

    private sealed class ScriptedFrames : IFrameSource
    {
        private readonly IReadOnlyList<Observation>[] _frames;

        public ScriptedFrames(params IReadOnlyList<Observation>[] frames) => _frames = frames;

        // 走到最后一帧后停在那里，模拟画面不再变化
        public IReadOnlyList<Observation> Next(long tick) =>
            _frames[(int)Math.Min(tick, _frames.Length - 1)];
    }
}
