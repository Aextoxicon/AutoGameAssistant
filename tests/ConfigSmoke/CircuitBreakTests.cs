using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

// 熔断只看已结算的断言，样本不足不判，命中先熔断再谈自救
public class CircuitBreakTests
{
    [Fact]
    public void IntermittentGaps_TripBreakerBeforeGapThreshold()
    {
        // 阈值10，累计gap只到5，靠失败率触发
        var session = new SessionState(10, 3);
        EpisodeContext context = Context(Alternating, session);

        EpisodeResult result = new TickLoop().Run(context, 15);

        Assert.True(result.Suspended);
        FailureTick stop = Assert.IsType<FailureTick>(result.Failure.StopReason);
        Assert.Equal(FailureCodes.CircuitBreak, stop.Code);
        Assert.Equal(FailureCategory.Gap, stop.Category);
        Assert.False(stop.Recoverable);
        Assert.True(stop.Tick >= 8, "样本没攒够就熔断了");
        Assert.Equal(
            RunState.Halted,
            Assert.Single(result.Events, e => e.Reason == FailureCodes.CircuitBreak).MachineState);
    }

    [Fact]
    public void SamplesBelowMinimum_DoNotBreak()
    {
        // 连续gap阈值3，累计到3就挂起，此时样本不足8，熔断不该先触发
        var session = new SessionState(3, 3);
        EpisodeContext context = Context(Alternating, session);

        EpisodeResult result = new TickLoop().Run(context, 15);

        Assert.Equal("consecutive_gap", result.Failure.StopReason?.Code);
    }

    [Fact]
    public void BreakerFiresBeforeRetryBudgetIsSpent()
    {
        // tick0..7走else分支攒Warn，tick8切到必失败的断言分支
        var session = new SessionState(10, 3, retryBudget: 1);
        EpisodeContext context = Context(Branchy, session);

        EpisodeResult result = new TickLoop().Run(context, 12);

        Assert.Equal(FailureCodes.CircuitBreak, result.Failure.StopReason?.Code);
        Assert.Equal(FailureCategory.Fault, result.Failure.StopReason?.Category);
        // 熔断先于自救，额度不该被消耗
        Assert.Equal(0, session.RetryUsed);
    }

    [Fact]
    public void HealthyRun_NeverBreaks()
    {
        var session = new SessionState(3, 3);
        EpisodeContext context = Context(Tick => [Seen("noise")], session);

        EpisodeResult result = new TickLoop().Run(context, 12);

        Assert.False(result.Suspended);
        Assert.Empty(result.Failure.Failures);
    }

    // 期望引用的noise在奇数拍是Warn，偶数拍是Success
    private static IReadOnlyList<Observation> Alternating(long tick) =>
        [tick % 2 == 1 ? new Observation("noise", "", State.Warn) : Seen("noise")];

    // 前8拍没有go，只走else攒Warn，之后go出现，切到必失败的分支
    private static IReadOnlyList<Observation> Branchy(long tick)
    {
        List<Observation> frame = [];
        if (tick >= 8) { frame.Add(Seen("go")); }
        frame.Add(tick % 2 == 1 ? new Observation("noise", "", State.Warn) : Seen("noise"));
        return frame;
    }

    private static EpisodeContext Context(Func<long, IReadOnlyList<Observation>> frames, SessionState session) => new()
    {
        Config = Config(),
        Manifest = new BuildManifest(),
        Frames = new DelegateFrames(frames),
        LoopId = "a",
        Actions = new RecordingActionSink(),
        Session = session
    };

    private static GameConfig Config() => new()
    {
        Loop =
        [
            new LoopDef
            {
                Id = "a",
                Status = ExperienceStatus.Verified,
                Until = Signal("never"),
                Branches =
                [
                    new BranchDef
                    {
                        When = "go", Guard = Signal("go"), Do = "confirm", Next = Decision.SameLoop,
                        Expect = [Signal("nope")]
                    },
                    new BranchDef
                    {
                        When = "else", Do = "idle", Next = Decision.SameLoop, Expect = [Signal("noise")]
                    }
                ]
            }
        ],
        Action = new ActionIr
        {
            Verbs = [new VerbDef { Id = "idle" }, new VerbDef { Id = "confirm" }],
            Atomic = new AtomicActionDef { AssertAfter = [Signal("noise")] },
            OnAssertFail = new FailActionDef { Immediate = FailActionDef.SuspendNow }
        },
        FailurePolicy = new FailurePolicy
        {
            FallbackDefensive = "withdraw",
            Escalation = new EscalationDef { CircuitBreakFailRate = 0.3 }
        }
    };

    private static Predicate Signal(string source) => new()
    {
        Op = PredicateOp.SignalPresent, Source = source
    };

    private static Observation Seen(string id) => new(id, "1", State.Success);

    private sealed class DelegateFrames(Func<long, IReadOnlyList<Observation>> next) : IFrameSource
    {
        public IReadOnlyList<Observation> Next(long tick) => next(tick);
    }
}
