using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

// 断言失败只认环id自救，命中就复用跳转块，解析不到或额度用尽安全停机
public class FallbackTests
{
    [Fact]
    public void AssertFailure_RescuesToLoopAndKeepsRunning()
    {
        (GameConfig config, LoopDef start) = Config();
        var actions = new RecordingActionSink();
        var session = new SessionState(3, 3);
        EpisodeContext context = Context(config, start, actions, session);

        EpisodeResult result = new TickLoop().Run(context, 5);

        Assert.False(result.Suspended);
        Assert.Null(result.Failure.StopReason);
        Assert.Equal(1, session.RetryUsed);
        FailureTick failure = Assert.Single(result.Failure.Failures);
        Assert.Equal(FailureCodes.ExpectUnverifiable, failure.Code);
        Assert.True(failure.Recoverable);

        // 失败那拍自身记Fallback，跳转后按安全环继续跑
        TraceEvent failed = Assert.Single(result.Events, e => e.Kind == EventKind.Assert);
        Assert.Equal(RunState.Fallback, failed.MachineState);
        Assert.Equal(FailureCodes.ExpectUnverifiable, failed.Reason);
        Assert.Contains(result.Events, e => e.LoopId == "safe" && e.Action == "idle");
        // 自救不能破坏回放自证
        Assert.True(TextReplay.Verify(config, result.Events, actions.Recorded));
    }

    [Fact]
    public void FallbackTargetMissing_SuspendsWithUnavailable()
    {
        (GameConfig config, LoopDef start) = Config(fallback: "withdraw");
        var session = new SessionState(3, 3);
        EpisodeContext context = Context(config, start, session: session);

        EpisodeResult result = new TickLoop().Run(context, 4);

        Assert.True(result.Suspended);
        Assert.Equal(FailureCodes.FallbackUnavailable, result.Failure.StopReason?.Code);
        Assert.False(result.Failure.StopReason?.Recoverable);
        // 目标解析不到不消耗额度
        Assert.Equal(0, session.RetryUsed);
        Assert.Equal(RunState.Suspended, Assert.Single(result.Events, e => e.Kind == EventKind.Assert).MachineState);
    }

    [Fact]
    public void RetryBudgetExhausted_Halts()
    {
        (GameConfig config, LoopDef start) = Config();
        var session = new SessionState(3, 3, retryBudget: 0);
        EpisodeContext context = Context(config, start, session: session);

        EpisodeResult result = new TickLoop().Run(context, 4);

        Assert.True(result.Suspended);
        Assert.Equal(FailureCodes.FallbackExhausted, result.Failure.StopReason?.Code);
        Assert.Equal(RunState.Halted, Assert.Single(result.Events, e => e.Kind == EventKind.Assert).MachineState);
        Assert.Equal(0, session.RetryUsed);
    }

    [Fact]
    public void ImmediateSuspend_KeepsStopWithoutFallback()
    {
        (GameConfig config, LoopDef start) = Config(immediate: FailActionDef.SuspendNow);
        var session = new SessionState(3, 3);
        EpisodeContext context = Context(config, start, session: session);

        EpisodeResult result = new TickLoop().Run(context, 4);

        Assert.True(result.Suspended);
        Assert.Equal(FailureCodes.ExpectUnverifiable, result.Failure.StopReason?.Code);
        Assert.Equal(0, session.RetryUsed);
    }

    [Fact]
    public void UnresolvedFallback_ReportsTargetMissingFromLoopTable()
    {
        (GameConfig config, _) = Config(fallback: "withdraw");

        Assert.Equal("withdraw", ConfigValidator.UnresolvedFallback(config));

        config.FailurePolicy.FallbackDefensive = "safe";
        Assert.Null(ConfigValidator.UnresolvedFallback(config));
    }

    [Fact]
    public void Validator_RejectsUnknownImmediate()
    {
        (GameConfig config, _) = Config(immediate: "restart");

        IReadOnlyList<string> errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, x => x.Contains("on_assert_fail.immediate"));
    }

    // 起始环a的动作验收永不成立，安全环safe只空转，便于观察自救后的去向
    private static (GameConfig Config, LoopDef Start) Config(
        string fallback = "safe", string immediate = FailActionDef.FallbackDefensive)
    {
        LoopDef start = new()
        {
            Id = "a",
            Status = ExperienceStatus.Verified,
            Branches =
            [
                new BranchDef
                {
                    When = "go", Guard = Signal("go"), Do = "confirm", Next = Decision.SameLoop,
                    Expect = [Signal("nope")]
                }
            ]
        };

        LoopDef safe = new()
        {
            Id = "safe",
            Status = ExperienceStatus.Verified,
            Until = Signal("never"),
            Branches =
            [
                new BranchDef
                {
                    When = "else", Do = "idle", Next = Decision.SameLoop, Expect = [Signal("go")]
                }
            ]
        };

        GameConfig config = new()
        {
            Loop = [start, safe],
            Action = new ActionIr
            {
                Verbs = [new VerbDef { Id = "idle" }, new VerbDef { Id = "confirm" }],
                Atomic = new AtomicActionDef { AssertAfter = [Signal("go")] },
                OnAssertFail = new FailActionDef { Immediate = immediate }
            },
            FailurePolicy = new FailurePolicy { FallbackDefensive = fallback }
        };

        return (config, start);
    }

    private static EpisodeContext Context(
        GameConfig config, LoopDef start, IActionSink? actions = null, SessionState? session = null) => new()
    {
        Config = config,
        Manifest = new BuildManifest(),
        Frames = new FixedFrames([Seen("go")]),
        LoopId = start.Id,
        Actions = actions ?? new RecordingActionSink(),
        Session = session ?? new SessionState(3, 3)
    };

    private static Predicate Signal(string source) => new()
    {
        Op = PredicateOp.SignalPresent, Source = source
    };

    private static Observation Seen(string id) => new(id, "1", State.Success);

    private sealed class FixedFrames(IReadOnlyList<Observation> frame) : IFrameSource
    {
        public IReadOnlyList<Observation> Next(long tick) => frame;
    }
}
