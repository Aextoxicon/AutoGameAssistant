using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

// 看不清一律Warn，坏值不参与分支选择
public class ObservationPredicateTests
{
    private static readonly Observation[] Distance40 =
    [
        new Observation("distance", "40", State.Success)
    ];

    [Fact]
    public void SignalPresent_ReadableSignal_IsSuccess() =>
        Assert.Equal(State.Success, Eval(PredicateOp.SignalPresent, "distance", Distance40));

    [Fact]
    public void SignalPresent_MissingSignal_IsFail() =>
        Assert.Equal(State.Fail, Eval(PredicateOp.SignalPresent, "modal_text", Distance40));

    [Fact]
    public void SignalPresent_Unreadable_IsWarn() =>
        Assert.Equal(State.Warn, Eval(
            PredicateOp.SignalPresent, "distance", [new Observation("distance", "", State.Warn)]));

    [Fact]
    public void SignalAbsent_InvertsPresence() =>
        Assert.Equal(State.Success, Eval(PredicateOp.SignalAbsent, "modal_text", Distance40));

    [Fact]
    public void DistanceLte_BelowLimit_IsSuccess() =>
        Assert.Equal(State.Success, Eval(
            PredicateOp.DistanceLte, "distance",
            [new Observation("distance", "2", State.Success)], 3));

    [Fact]
    public void DistanceLte_AboveLimit_IsFail() =>
        Assert.Equal(State.Fail, Eval(PredicateOp.DistanceLte, "distance", Distance40, 3));

    [Fact]
    public void DistanceLte_NonNumericValue_IsWarn() =>
        Assert.Equal(State.Warn, Eval(
            PredicateOp.DistanceLte, "distance",
            [new Observation("distance", "far", State.Success)], 3));

    [Fact]
    public void DistanceLte_WithoutLimit_IsWarn() =>
        Assert.Equal(State.Warn, Eval(PredicateOp.DistanceLte, "distance", Distance40));

    [Fact]
    public void Negate_FlipsDecidedOnly()
    {
        Assert.Equal(State.Success, Eval(PredicateOp.SignalPresent, "modal_text", Distance40, negate: true));
        Assert.Equal(State.Warn, Eval(
            PredicateOp.SignalPresent, "distance",
            [new Observation("distance", "", State.Warn)], negate: true));
    }

    [Fact]
    public void UnsupportedOp_IsWarn() =>
        Assert.Equal(State.Warn, Eval(PredicateOp.DistanceMonotonicDown, "distance", Distance40));

    [Fact]
    public void MissingGuard_IsWarn() =>
        Assert.Equal(State.Warn, ObservationPredicate.Evaluate(null, Distance40));

    [Fact]
    public void OcrContains_TextFromThatRoi_IsSuccess() =>
        Assert.Equal(State.Success, EvalText(
            PredicateOp.OcrContains, "c3", "进行生涯模式",
            [new Observation("primary_button", "进行 生涯模式", State.Success, "c3")]));

    [Fact]
    public void OcrContains_FoldsSpacesAndFullWidth() =>
        Assert.Equal(State.Success, EvalText(
            PredicateOp.OcrContains, "c3", "收集4个",
            [new Observation("t_1", "收 集 ４ 个", State.Success, "c3")]));

    [Fact]
    public void OcrContains_RoiSeenWithoutThatText_IsFail() =>
        Assert.Equal(State.Fail, EvalText(
            PredicateOp.OcrContains, "c3", "进行生涯模式",
            [new Observation("primary_button", "设置", State.Success, "c3")]));

    [Fact]
    public void OcrContains_RoiNeverObserved_IsWarn() =>
        Assert.Equal(State.Warn, EvalText(
            PredicateOp.OcrContains, "c9", "进行生涯模式",
            [new Observation("primary_button", "进行生涯模式", State.Success, "c3")]));

    [Fact]
    public void OcrContains_EmptySource_MatchesAnyRoi() =>
        Assert.Equal(State.Success, EvalText(
            PredicateOp.OcrContains, "", "进行生涯模式",
            [new Observation("primary_button", "进行生涯模式", State.Success, "c7")]));

    [Fact]
    public void OcrContains_EmptySource_MatchesRoiOutsideDeclaration() =>
        Assert.Equal(State.Success, EvalText(
            PredicateOp.OcrContains, "", "设置",
            [new Observation("t_1", "设置", State.Success, "")]));

    [Fact]
    public void OcrContains_EmptySource_NoMatch_IsFail() =>
        Assert.Equal(State.Fail, EvalText(
            PredicateOp.OcrContains, "", "进行生涯模式",
            [new Observation("primary_button", "设置", State.Success, "c3")]));

    [Fact]
    public void OcrContains_EmptySource_NothingObserved_IsWarn() =>
        Assert.Equal(State.Warn, EvalText(
            PredicateOp.OcrContains, "", "进行生涯模式", []));

    [Fact]
    public void OcrContains_EmptySource_FoldsCjkSpaces() =>
        Assert.Equal(State.Success, EvalText(
            PredicateOp.OcrContains, "", "进行生涯模式",
            [new Observation("primary_button", "进行 生涯 模式", State.Success, "c3")]));

    [Fact]
    public void Sentinel_Hit_IsSuccess() =>
        Assert.Equal(State.Success, Eval(
            PredicateOp.Sentinel, "red_alert",
            [new Observation("red_alert", "0.03", State.Success)]));

    [Fact]
    public void Sentinel_NoHit_IsFail() =>
        Assert.Equal(State.Fail, Eval(
            PredicateOp.Sentinel, "red_alert",
            [new Observation("red_alert", "0.0", State.Absent)]));

    private static State EvalText(
        PredicateOp op, string source, string text, Observation[] observations) =>
        ObservationPredicate.Evaluate(
            new Predicate { Op = op, Source = source, Text = text }, observations);

    private static State Eval(
        PredicateOp op, string source, Observation[] observations,
        double? value = null, bool negate = false) =>
        ObservationPredicate.Evaluate(
            new Predicate { Op = op, Source = source, Value = value, Negate = negate },
            observations);
}
