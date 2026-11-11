using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class HealthGateTests
{
    [Fact]
    public void Check_CaptureFail_ReportsCaptureLost()
    {
        List<Observation> observations =
        [
            new(HealthGate.CaptureSignal, "0", State.Fail),
            new(HealthGate.OcrSignal, "0", State.Warn)
        ];

        Assert.Equal(HealthGate.CaptureLost, HealthGate.Check(observations));
    }

    [Fact]
    public void Check_OcrFail_ReportsOcrUnavailable()
    {
        List<Observation> observations =
        [
            new(HealthGate.CaptureSignal, "1", State.Success),
            new(HealthGate.OcrSignal, "0", State.Fail)
        ];

        Assert.Equal(HealthGate.OcrUnavailable, HealthGate.Check(observations));
    }

    [Fact]
    public void Check_BothFail_ReportsUpstreamOne()
    {
        List<Observation> observations =
        [
            new(HealthGate.CaptureSignal, "0", State.Fail),
            new(HealthGate.OcrSignal, "0", State.Fail)
        ];

        Assert.Equal(HealthGate.CaptureLost, HealthGate.Check(observations));
    }

    [Fact]
    public void Check_HealthyOrMissing_ReturnsNull()
    {
        List<Observation> healthy =
        [
            new(HealthGate.CaptureSignal, "1", State.Success),
            new(HealthGate.OcrSignal, "1", State.Success)
        ];
        List<Observation> withoutOcrSignal = [new(HealthGate.CaptureSignal, "1", State.Success)];
        List<Observation> warnOnly =
        [
            new(HealthGate.CaptureSignal, "1", State.Success),
            new(HealthGate.OcrSignal, "0", State.Warn)
        ];

        Assert.Null(HealthGate.Check(healthy));
        Assert.Null(HealthGate.Check(withoutOcrSignal));
        Assert.Null(HealthGate.Check(warnOnly));
        Assert.Null(HealthGate.Check([]));
    }

    [Fact]
    public void TickLoop_CaptureFail_SuspendsAsHealth_WithoutGapCount()
    {
        var session = new SessionState(3, 3);
        var context = new EpisodeContext
        {
            Config = Config(),
            Manifest = new BuildManifest(),
            Frames = new HealthFrameSource(State.Fail, State.Warn),
            Session = session
        };

        EpisodeResult result = new TickLoop().Run(context, 5);

        Assert.Equal(1, result.Ticks);
        Assert.True(result.Suspended);
        Assert.Equal(0, result.Actions);
        TraceEvent only = Assert.Single(result.Events);
        Assert.Equal(EventKind.Health, only.Kind);
        Assert.Equal(RunState.Suspended, only.MachineState);
        Assert.Equal(HealthGate.CaptureLost, only.Reason);
        // 健康位不参与gap计数，否则设备坏了会被记成画面待定
        Assert.Equal(0, session.ConsecutiveGapCount);
        Assert.Empty(session.PendingGaps);
    }

    [Fact]
    public void TickLoop_OcrFail_SuspendsAsHealth()
    {
        var session = new SessionState(3, 3);
        var context = new EpisodeContext
        {
            Config = Config(),
            Manifest = new BuildManifest(),
            Frames = new HealthFrameSource(State.Success, State.Fail),
            Session = session
        };

        EpisodeResult result = new TickLoop().Run(context, 5);

        Assert.Equal(1, result.Ticks);
        Assert.Equal(HealthGate.OcrUnavailable, result.Events[0].Reason);
        Assert.Equal(EventKind.Health, result.Events[0].Kind);
        Assert.Equal(0, session.ConsecutiveGapCount);
    }

    [Fact]
    public void TickLoop_HealthWarn_DoesNotSuspend()
    {
        var session = new SessionState(3, 3);
        var context = new EpisodeContext
        {
            Config = Config(),
            Manifest = new BuildManifest(),
            Frames = new HealthFrameSource(State.Success, State.Warn),
            Session = session
        };

        EpisodeResult result = new TickLoop().Run(context, 3);

        Assert.Equal(3, result.Ticks);
        Assert.All(result.Events, x => Assert.NotEqual(EventKind.Health, x.Kind));
    }

    [Fact]
    public void ElementFrameSource_EmptyFrame_ReportsCaptureFailAndOcrWarn()
    {
        var source = new ElementFrameSource(
            Config(), new EmptyCapture(), new LiveOcr(), new HsvPixelSentinel(), 16, 16);

        IReadOnlyList<Observation> observations = source.Next(0);

        Assert.Equal(State.Fail, observations[0].Tri);
        Assert.Equal(HealthGate.CaptureSignal, observations[0].SignalId);
        // 没画面等于没跑OCR，不能把引擎判成坏
        Assert.Equal(State.Warn, observations[1].Tri);
        Assert.Equal(HealthGate.OcrSignal, observations[1].SignalId);
    }

    [Fact]
    public void ElementFrameSource_UnavailableOcr_ReportsOcrFail()
    {
        var source = new ElementFrameSource(
            Config(), new BlackCapture(), new DeadOcr(), new HsvPixelSentinel(), 16, 16);

        IReadOnlyList<Observation> observations = source.Next(0);

        Assert.Equal(State.Success, observations[0].Tri);
        Assert.Equal(State.Fail, observations[1].Tri);
        Assert.Equal(HealthGate.OcrSignal, observations[1].SignalId);
        Assert.Equal(HealthGate.OcrUnavailable, HealthGate.Check(observations));
    }

    [Fact]
    public void ElementFrameSource_LiveOcr_ReportsOcrOk()
    {
        var source = new ElementFrameSource(
            Config(), new BlackCapture(), new LiveOcr(), new HsvPixelSentinel(), 16, 16);

        IReadOnlyList<Observation> observations = source.Next(0);

        Assert.Equal(State.Success, observations[1].Tri);
        Assert.Null(HealthGate.Check(observations));
    }

    private static GameConfig Config() => new()
    {
        CoordinateTable = new CoordinateTable
        {
            Rois = [new RoiDef { Id = "c3", Pct = [0.3, 0.02, 0.4, 0.06] }],
            MoveVec = new MoveVecDef { PwmMs = 120 }
        },
        Action = new ActionIr
        {
            Verbs = [new VerbDef { Id = "move_vec" }],
            // 断言盯capture_ok，健康门失效时这条会落进gap计数，用来区分两条路径
            Atomic = new AtomicActionDef
            {
                AssertAfter =
                [
                    new Predicate { Op = PredicateOp.SignalPresent, Source = HealthGate.CaptureSignal }
                ]
            }
        }
    };

    private sealed class HealthFrameSource(State capture, State ocr) : IFrameSource
    {
        public IReadOnlyList<Observation> Next(long tick) =>
        [
            new(HealthGate.CaptureSignal, capture == State.Success ? "1" : "0", capture),
            new(HealthGate.OcrSignal, ocr == State.Success ? "1" : "0", ocr)
        ];
    }

    private sealed class EmptyCapture : ICaptureBackend
    {
        public string Id => "fake_capture";
        public bool Available => true;

        public RoiFrame ReadRoi(string roiId, long tick) =>
            new(roiId, tick, ReadOnlyMemory<byte>.Empty, 0, 0, 0);
    }

    private sealed class BlackCapture : ICaptureBackend
    {
        public string Id => "fake_capture";
        public bool Available => true;

        public RoiFrame ReadRoi(string roiId, long tick) =>
            new(roiId, tick, new byte[16 * 16 * 4], 16, 16, 16 * 4);
    }

    private sealed class LiveOcr : IOcrSource
    {
        public string Id => "fake_ocr";
        public bool Available => true;

        public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec) => [];
    }

    private sealed class DeadOcr : IOcrSource
    {
        public string Id => "fake_ocr";
        public bool Available => false;

        public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec) => [];
    }
}
