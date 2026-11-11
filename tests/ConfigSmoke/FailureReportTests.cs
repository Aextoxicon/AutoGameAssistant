using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

// 失败在emit同时派生FailureTick，流转不收录
public class FailureReportTests
{
    [Fact]
    public void HealthFailure_IsFaultNotRecoverable()
    {
        EpisodeContext context = Context(new HealthFrames(State.Fail, State.Warn));

        EpisodeResult result = new TickLoop().Run(context, 5);

        FailureReport report = result.Failure;
        Assert.True(report.Stopped);
        FailureTick stop = Assert.IsType<FailureTick>(report.StopReason);
        Assert.Equal(HealthGate.CaptureLost, stop.Code);
        Assert.Equal(FailureCategory.Fault, stop.Category);
        Assert.False(stop.Recoverable);
        // 字段取自那一条Health的trace
        TraceEvent trace = Assert.Single(result.Events);
        Assert.Equal(trace.Tick, stop.Tick);
        Assert.Equal(trace.LoopId, stop.LoopId);
        Assert.Equal(trace.SignalId, stop.SignalId);
        Assert.Equal(trace.Assert, stop.Assert);
        Assert.Equal(0, report.Gaps);
    }

    [Fact]
    public void AssertFailure_WithSuspendPolicyIsFault()
    {
        LoopDef loop = Loop(new BranchDef
        {
            When = "go", Guard = Signal("go"), Do = "confirm", Next = "same_loop",
            Expect = [Signal("nope")]
        });
        EpisodeContext context = Context(new ScriptedFrames([Seen("go")]), loop);

        EpisodeResult result = new TickLoop().Run(context, 4);

        FailureReport report = result.Failure;
        FailureTick stop = Assert.IsType<FailureTick>(report.StopReason);
        Assert.Equal(FailureCodes.ExpectUnverifiable, stop.Code);
        Assert.Equal(FailureCategory.Fault, stop.Category);
        // 配的是立即挂起，没有自救接住这次失败
        Assert.False(stop.Recoverable);
    }

    [Fact]
    public void GapAccumulates_ThenStopReasonIsTheReachedGap()
    {
        // confirm后expect=done，帧里done恒Absent→Warn，第一拍留痕，第二拍达阈值停车
        LoopDef loop = Loop(new BranchDef
        {
            When = "go", Guard = Signal("go"), Do = "confirm", Next = "same_loop",
            Expect = [Signal("done")]
        });
        var session = new SessionState(2, 3);
        EpisodeContext context = Context(
            new ScriptedFrames([Seen("go"), Absent("done"), Absent("done"), Absent("done")]),
            loop, session);

        EpisodeResult result = new TickLoop().Run(context, 4);

        FailureReport report = result.Failure;
        Assert.True(report.Stopped);
        Assert.Equal(FailureCategory.Gap, Assert.IsType<FailureTick>(report.StopReason).Category);
        Assert.Equal("consecutive_gap", report.StopReason.Code);
        Assert.True(report.Gaps >= 2);
        Assert.All(report.Failures, x => Assert.Equal(FailureCategory.Gap, x.Category));
    }

    [Fact]
    public void CleanExit_HasEmptyReport()
    {
        LoopDef loop = new()
        {
            Id = "a",
            Status = ExperienceStatus.Verified,
            Until = Signal("done"),
            Branches = [new BranchDef { When = "else", Do = "idle", Next = Decision.SameLoop }]
        };
        EpisodeContext context = Context(new ScriptedFrames([Seen("done")]), loop);

        EpisodeResult result = new TickLoop().Run(context, 3);

        Assert.False(result.Suspended);
        Assert.False(result.Failure.Stopped);
        Assert.Null(result.Failure.StopReason);
        Assert.Empty(result.Failure.Failures);
        Assert.Equal(0, result.Failure.Gaps);
    }

    private static EpisodeContext Context(
        IFrameSource frames, LoopDef? loop = null, SessionState? session = null) => new()
    {
        Config = new GameConfig
        {
            Loop = [loop ?? DefaultLoop()],
            Action = new ActionIr
            {
                Verbs = [new VerbDef { Id = "idle" }, new VerbDef { Id = "confirm" }],
                // 本组用例只验失败分类，不自救
                OnAssertFail = new FailActionDef { Immediate = FailActionDef.SuspendNow }
            }
        },
        Manifest = new BuildManifest(),
        Frames = frames,
        Session = session ?? new SessionState(3, 3)
    };

    private static LoopDef DefaultLoop() => Loop(new BranchDef
    {
        When = "else", Do = "idle", Next = Decision.SameLoop
    });

    private static LoopDef Loop(BranchDef branch) => new()
    {
        Id = "a", Status = ExperienceStatus.Verified, Branches = [branch]
    };

    private static Predicate Signal(string source) => new()
    {
        Op = PredicateOp.SignalPresent, Source = source
    };

    private static Observation Seen(string id) => new(id, "1", State.Success);
    private static Observation Absent(string id) => new(id, "", State.Absent);

    private sealed class ScriptedFrames(params IReadOnlyList<Observation>[] frames) : IFrameSource
    {
        public IReadOnlyList<Observation> Next(long tick) =>
            frames[(int)Math.Min(tick, frames.Length - 1)];
    }

    private sealed class HealthFrames(State capture, State ocr) : IFrameSource
    {
        public IReadOnlyList<Observation> Next(long tick) =>
        [
            new(HealthGate.CaptureSignal, "0", capture),
            new(HealthGate.OcrSignal, "0", ocr)
        ];
    }
}
