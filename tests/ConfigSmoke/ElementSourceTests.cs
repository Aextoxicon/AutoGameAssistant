using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ElementSourceTests
{
    private const int FrameWidth = 1920;
    private const int FrameHeight = 1080;

    private static GameConfig Config(string guardRoi = "c3") => new()
    {
        CoordinateTable = new CoordinateTable
        {
            Rois =
            [
                new RoiDef { Id = "c3", Pct = [0.3, 0.02, 0.4, 0.06] },
                new RoiDef { Id = "c9", Pct = [0.1, 0.8, 0.3, 0.1] }
            ],
            Sentinels =
            [
                new SentinelDef
                {
                    Id = "red_alert", RoiRef = "c3",
                    HsvMin = [0.0, 0.7, 0.7], HsvMax = [0.03, 1.0, 1.0], MinRatio = 0.01
                }
            ],
            MoveVec = new MoveVecDef { PwmMs = 120 }
        },
        SemanticTable =
        [
            new SemanticElement
            {
                Id = "primary_button", Kind = SemanticKind.Button,
                When = new Predicate { Op = PredicateOp.OcrContains, Source = "c3", Text = "继续" }
            }
        ],
        Action = new ActionIr
        {
            Verbs = [new VerbDef { Id = "move_vec" }, new VerbDef { Id = "confirm" }],
            Atomic = new AtomicActionDef { MaxMs = 90 }
        },
        Loop =
        [
            new LoopDef
            {
                Id = "enter_mode", Status = ExperienceStatus.Verified,
                Branches =
                [
                    new BranchDef
                    {
                        When = "see_continue", Do = "confirm", Next = "same_loop",
                        Guard = new Predicate
                        {
                            Op = PredicateOp.OcrContains, Source = guardRoi, Text = "继续"
                        }
                    },
                    new BranchDef { When = "else", Do = "move_vec", Next = "same_loop" }
                ]
            }
        ]
    };

    private static OcrLine Line(string text, double x, double y) =>
        new("", text, 1.0, new OcrBox(text, x, y, 120, 30));

    private static ObservationFrame Frame(GameConfig config, params OcrLine[] lines) =>
        new ObservationCompiler(config, FrameWidth, FrameHeight)
            .Compile(new ObservationEvidence(
                lines, [], new HashSet<string>(StringComparer.Ordinal) { "capture_ok" }));

    [Fact]
    public void From_KeepsPrimarySignalFirst()
    {
        GameConfig config = Config();
        List<Observation> observations = ElementObservations.From(Frame(config, Line("继 续", 600, 25)));

        Assert.Equal("capture_ok", observations[0].SignalId);
        Assert.Equal(State.Success, observations[0].Tri);
    }

    [Fact]
    public void From_CarriesElementIdTextAndRoi()
    {
        GameConfig config = Config();
        List<Observation> observations = ElementObservations.From(Frame(config, Line("继 续", 600, 25)));

        Observation button = Assert.Single(observations, x => x.SignalId == "primary_button");
        Assert.Equal("继续", button.Value);
        Assert.Equal("c3", button.RoiId);
        Assert.Equal(State.Success, button.Tri);
    }

    [Fact]
    public void From_KeepsDeclaredButUnseenElementAsAbsent()
    {
        GameConfig config = Config();
        List<Observation> observations = ElementObservations.From(Frame(config));

        Observation button = Assert.Single(observations, x => x.SignalId == "primary_button");
        Assert.Equal(State.Absent, button.Tri);
        Assert.Equal("c3", button.RoiId);
    }

    [Fact]
    public void AppendSentinels_AddsRatioAndAbsentWhenNoMatch()
    {
        GameConfig config = Config();
        List<Observation> observations = ElementObservations.From(Frame(config));
        ElementObservations.AppendSentinels(
            observations, [new PixelHit("red_alert", 0, 0.0025)]);

        Observation sentinel = Assert.Single(observations, x => x.SignalId == "red_alert");
        Assert.Equal(State.Absent, sentinel.Tri);
        Assert.Equal("0.0025", sentinel.Value);
    }

    [Fact]
    public void Decide_PicksBranchByElementText()
    {
        GameConfig config = Config();
        List<Observation> observations = ElementObservations.From(Frame(config, Line("继 续", 600, 25)));

        ActionIntent? intent = AutoGameAssistant.Core.Handlers.Evaluate.Decide(config, observations)?.Action;

        Assert.NotNull(intent);
        Assert.Equal("confirm", intent.Value.Verb);
    }

    [Fact]
    public void Decide_FallsBackToElseWhenRoiNotObserved()
    {
        // 判据指向没在观测向量里的ROI，只能答不知道，于是落到else而不是误判成“没看到”
        GameConfig config = Config(guardRoi: "c9");
        List<Observation> observations = ElementObservations.From(Frame(config, Line("继 续", 600, 25)));

        ActionIntent? intent = AutoGameAssistant.Core.Handlers.Evaluate.Decide(config, observations)?.Action;

        Assert.NotNull(intent);
        Assert.Equal("move_vec", intent.Value.Verb);
    }

    [Fact]
    public void CaptureFailure_IsStoppedByHealthGateNotByDecide()
    {
        // 整帧否决改由健康门负责，决策层不再自己拦唯一一条Fail
        List<Observation> observations = [new Observation("capture_ok", "0", State.Fail)];

        Assert.Equal(HealthGate.CaptureLost, HealthGate.Check(observations));
    }

    [Fact]
    public void Replay_RebuildsFromTracedSignals()
    {
        GameConfig config = Config();
        List<Observation> observations = ElementObservations.From(Frame(config, Line("继 续", 600, 25)));

        var traceEvent = new TraceEvent
        {
            Tick = 0,
            SignalId = observations[0].SignalId,
            Value = observations[0].Value,
            Tri = observations[0].Tri,
            Action = "confirm",
            Sent = true,
            Signals = [.. observations.Select(x => new TracedSignal
            {
                SignalId = x.SignalId, RoiId = x.RoiId, Value = x.Value, Tri = x.Tri
            })]
        };

        Assert.True(TextReplay.Verify(config, [traceEvent], [new ActionIntent("confirm", 90)]));
    }
}
