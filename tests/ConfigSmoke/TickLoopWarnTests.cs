using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class TickLoopWarnTests
{
    [Fact]
    public void Warn_BelowThreshold_KeepsRunning_AndMarksGapEvents()
    {
        var session = new SessionState(consecutiveGapThreshold: 5, recalibrationBudget: 3);
        var actions = new RecordingActionSink();
        var context = new EpisodeContext
        {
            Config = Load().Config!,
            Manifest = new BuildManifest(),
            Frames = new WarnFrameSource(),
            Session = session,
            Actions = actions
        };

        EpisodeResult result = new TickLoop().Run(context, 4);

        // 断言晚一拍：第一拍只发动作，第二拍才结算出Warn
        Assert.Equal(4, result.Ticks);
        Assert.False(result.Suspended);
        Assert.Equal(EventKind.Branch, result.Events[0].Kind);
        Assert.False(result.Events[0].Asserted);
        Assert.Equal(State.Success, result.Events[0].Assert);
        Assert.All(result.Events.Skip(1), x => Assert.Equal(State.Warn, x.Assert));
        Assert.All(result.Events.Skip(1), x => Assert.Equal(EventKind.Gap, x.Kind));
        Assert.All(result.Events, x => Assert.Equal(RunState.Running, x.MachineState));
        Assert.Equal(3, session.ConsecutiveGapCount);
        Assert.Single(session.PendingGaps);
    }

    [Fact]
    public void Warn_ReachesThreshold_Suspends_AndRecordsReason()
    {
        var session = new SessionState(consecutiveGapThreshold: 3, recalibrationBudget: 3);
        var actions = new RecordingActionSink();
        var context = new EpisodeContext
        {
            Config = Load().Config!,
            Manifest = new BuildManifest(),
            Frames = new WarnFrameSource(),
            Session = session,
            Actions = actions
        };

        EpisodeResult result = new TickLoop().Run(context, 8);

        Assert.Equal(4, result.Ticks);
        Assert.True(result.Suspended);
        Assert.Equal(3, session.ConsecutiveGapCount);
        Assert.Single(session.PendingGaps);
        TraceEvent last = result.Events[^1];
        Assert.Equal(EventKind.Gap, last.Kind);
        Assert.Equal(RunState.Suspended, last.MachineState);
        Assert.Equal("consecutive_gap", last.Reason);
    }

    [Fact]
    public void Fail_StillHardStops_WithoutGapQueue()
    {
        GameConfig config = Load().Config!;
        config.Action.Atomic.AssertAfter.Clear();
        var session = new SessionState(3, 3);
        var context = new EpisodeContext
        {
            Config = config,
            Manifest = new BuildManifest(),
            Frames = new WarnFrameSource(),
            Session = session
        };

        EpisodeResult result = new TickLoop().Run(context, 6);

        // 动作后没有验收标准，下一拍直接判Fail，不给gap计数
        Assert.Equal(2, result.Ticks);
        Assert.True(result.Suspended);
        Assert.Equal(State.Fail, result.Events[^1].Assert);
        Assert.Equal(RunState.Suspended, result.Events[^1].MachineState);
        Assert.Empty(session.PendingGaps);
    }

    [Fact]
    public void Success_Path_LeavesGapQueueEmpty()
    {
        var session = new SessionState(3, 3);
        var context = new EpisodeContext
        {
            Config = Load().Config!,
            Manifest = new BuildManifest(),
            Frames = new FakeFrameSource(),
            Session = session
        };

        EpisodeResult result = new TickLoop().Run(context, 5);

        Assert.False(result.Suspended);
        Assert.Equal(0, session.ConsecutiveGapCount);
        Assert.Empty(session.PendingGaps);
        Assert.All(result.Events, x => Assert.Equal(State.Success, x.Assert));
    }

    [Fact]
    public void EnqueueGap_Dedups_AndDequeueIsFifo()
    {
        var session = new SessionState(3, 3);

        Assert.True(session.EnqueueGap("g1"));
        Assert.False(session.EnqueueGap("g1"));
        Assert.True(session.EnqueueGap("g2"));
        Assert.Equal(2, session.PendingGaps.Count);

        Assert.True(session.TryDequeueGap(out string first));
        Assert.Equal("g1", first);
        Assert.True(session.TryDequeueGap(out string second));
        Assert.Equal("g2", second);
        Assert.False(session.TryDequeueGap(out string empty));
        Assert.Empty(empty);
    }

    private static LoadResult Load() => ConfigLoader.Load(FindConfig());

    private static string FindConfig()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", "game.example.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到config/game.example.json");
    }

    private sealed class WarnFrameSource : IFrameSource
    {
        // 信号在但看不清才叫Warn，缺信号是Fail，两者在观测层就得分清
        public IReadOnlyList<Observation> Next(long tick) =>
        [
            new Observation("distance", "12", State.Success),
            new Observation("capture_ok", "0", State.Warn)
        ];
    }
}
