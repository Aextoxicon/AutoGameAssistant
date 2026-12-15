using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class PredicateEvaluatorTests
{
    private const int FrameWidth = 1920;
    private const int FrameHeight = 1080;

    private static PredicateEvaluator Evaluator() => new(Table(), FrameWidth, FrameHeight);

    private static CoordinateTable Table() => new()
    {
        Rois =
        [
            new RoiDef { Id = "c3", Pct = [0.3, 0.02, 0.4, 0.06] },
            new RoiDef { Id = "c7", Pct = [0.42, 0.4, 0.16, 0.2] }
        ],
        Sentinels =
        [
            new SentinelDef
            {
                Id = "red_alert", RoiRef = "c7",
                HsvMin = [0.0, 0.7, 0.7], HsvMax = [0.03, 1.0, 1.0], MinRatio = 0.01
            }
        ]
    };

    private static ObservationEvidence Evidence(
        IReadOnlyList<OcrLine>? lines = null,
        IReadOnlyList<PixelHit>? hits = null,
        params string[] signals) =>
        new(lines ?? [], hits ?? [], new HashSet<string>(signals, StringComparer.Ordinal));

    private static OcrLine Line(string text, double x, double y) =>
        new("c3", text, 1.0, new OcrBox(text, x, y, 120, 30));

    [Fact]
    public void OcrContains_HitsLineInsideRoi()
    {
        Predicate predicate = new() { Op = PredicateOp.OcrContains, Source = "c3", Text = "继续" };
        ObservationEvidence evidence = Evidence([Line("继 续", 600, 30)]);

        Assert.True(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void OcrContains_IgnoresOcrSpacingAndWidthDifferences()
    {
        Predicate predicate = new() { Op = PredicateOp.OcrContains, Source = "c3", Text = "收集4个" };
        ObservationEvidence evidence = Evidence([Line("收 集 ４ 个", 600, 30)]);

        Assert.True(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void OcrContains_MissesLineOutsideRoi()
    {
        Predicate predicate = new() { Op = PredicateOp.OcrContains, Source = "c3", Text = "继续" };
        ObservationEvidence evidence = Evidence([Line("继 续", 200, 800)]);

        Assert.False(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void OcrContains_MissesUnknownRoi()
    {
        Predicate predicate = new() { Op = PredicateOp.OcrContains, Source = "no_such_roi", Text = "继续" };
        ObservationEvidence evidence = Evidence([Line("继续", 600, 30)]);

        Assert.False(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void Sentinel_HitsAboveMinRatio()
    {
        Predicate predicate = new() { Op = PredicateOp.Sentinel, Source = "red_alert" };
        ObservationEvidence evidence = Evidence(hits: [new PixelHit("red_alert", 900, 0.03)]);

        Assert.True(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void Sentinel_MissesBelowMinRatio()
    {
        Predicate predicate = new() { Op = PredicateOp.Sentinel, Source = "red_alert" };
        ObservationEvidence evidence = Evidence(hits: [new PixelHit("red_alert", 20, 0.001)]);

        Assert.False(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void HsvRange_ResolvesThroughSentinelDefinition()
    {
        Predicate predicate = new() { Op = PredicateOp.HsvRange, Source = "red_alert" };
        ObservationEvidence evidence = Evidence(hits: [new PixelHit("red_alert", 900, 0.03)]);

        Assert.True(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void SignalPresent_And_Absent_ReadEvidenceSet()
    {
        ObservationEvidence evidence = Evidence(signals: "focus");
        Predicate present = new() { Op = PredicateOp.SignalPresent, Source = "focus" };
        Predicate absent = new() { Op = PredicateOp.SignalAbsent, Source = "focus" };

        Assert.True(Evaluator().Evaluate(present, evidence));
        Assert.False(Evaluator().Evaluate(absent, evidence));
    }

    [Fact]
    public void Negate_InvertsResult()
    {
        Predicate predicate = new()
        {
            Op = PredicateOp.OcrContains, Source = "c3", Text = "继续", Negate = true
        };

        Assert.False(Evaluator().Evaluate(predicate, Evidence([Line("继 续", 600, 30)])));
        Assert.True(Evaluator().Evaluate(predicate, Evidence()));
    }

    [Fact]
    public void UnknownOp_ReturnsFalse()
    {
        Predicate predicate = new() { Op = PredicateOp.DistanceLte, Source = "distance", Value = 3 };

        Assert.False(Evaluator().Evaluate(predicate, Evidence(signals: "distance")));
    }

    [Fact]
    public void ExactMode_IgnoresOcrNoise()
    {
        // 默认Exact子串：错一字不命中，保持现有确定性行为
        Predicate predicate = new() { Op = PredicateOp.OcrContains, Source = "c3", Text = "完成任务" };
        ObservationEvidence evidence = Evidence([Line("完成仟务", 600, 30)]);

        Assert.False(Evaluator().Evaluate(predicate, evidence));
    }

    [Fact]
    public void FuzzyMode_MatchesOcrNoise()
    {
        Predicate predicate = new() { Op = PredicateOp.OcrContains, Source = "c3", Text = "完成任务" };
        ObservationEvidence evidence = Evidence([Line("完成仟务", 600, 30)]);
        PredicateEvaluator evaluator = new(Table(), FrameWidth, FrameHeight,
            new AnchorMatchOptions(AnchorMatchMode.Fuzzy));

        Assert.True(evaluator.Evaluate(predicate, evidence));
    }

    [Fact]
    public void FuzzyMode_StillRespectsRoiAndNegate()
    {
        Predicate predicate = new()
        {
            Op = PredicateOp.OcrContains, Source = "c3", Text = "完成任务", Negate = true
        };
        PredicateEvaluator evaluator = new(Table(), FrameWidth, FrameHeight,
            new AnchorMatchOptions(AnchorMatchMode.Fuzzy));

        // 行在ROI内且模糊命中，取反后为false
        Assert.False(evaluator.Evaluate(predicate, Evidence([Line("完成仟务", 600, 30)])));
        // 行在ROI外不参与，未命中，取反后为true
        Assert.True(evaluator.Evaluate(predicate, Evidence([Line("完成仟务", 200, 800)])));
    }
}
