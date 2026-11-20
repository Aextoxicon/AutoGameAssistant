using System.Globalization;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 只凭观测向量判定，不碰像素与OCR
// Success成立，Fail不成立，Warn证据不足，Warn一律不选中分支，落到else兜底
public static class ObservationPredicate
{
    public static State Evaluate(Predicate? predicate, IReadOnlyList<Observation> observations)
    {
        if (predicate is null)
        {
            return State.Warn;
        }

        State result = EvaluateCore(predicate, observations);
        return predicate.Negate ? Flip(result) : result;
    }

    private static State EvaluateCore(Predicate predicate, IReadOnlyList<Observation> observations) =>
        predicate.Op switch
        {
            PredicateOp.SignalPresent => Presence(predicate, observations),
            PredicateOp.SignalAbsent => Flip(Presence(predicate.Source, null, observations)),
            PredicateOp.DistanceLte => Numeric(predicate, observations, (actual, limit) => actual <= limit),
            PredicateOp.EnemyHpDeltaLt => Numeric(predicate, observations, (actual, limit) => actual < limit),
            // source是ROI，看这块区域里的文本包不包含判据
            PredicateOp.OcrContains => Contains(predicate, observations),
            // 哨兵已按min_ratio判过，观测只看命中与否
            PredicateOp.Sentinel or PredicateOp.HsvRange => Presence(predicate.Source, null, observations),
            // 跨tick类单帧答不了，交给C档
            _ => State.Warn
        };

    private static State Flip(State state) => state switch
    {
        State.Success => State.Fail,
        State.Fail => State.Success,
        _ => State.Warn
    };

    // 观测里没有这个信号即视为不存在，与元素表的Absent同义
    // 带value的断言按数值比，否则看信号在不在
    private static State Presence(Predicate predicate, IReadOnlyList<Observation> observations) =>
        Presence(predicate.Source, predicate.Value, observations);

    private static State Presence(
        string signalId, double? limit, IReadOnlyList<Observation> observations)
    {
        if (limit is { } bound)
        {
            return NumericObservation(signalId, bound, observations, (a, b) => a <= b);
        }

        bool seen = false;
        foreach (Observation item in observations)
        {
            if (!item.SignalId.Equals(signalId, StringComparison.Ordinal)) { continue; }
            if (item.Tri == State.Success) { return State.Success; }
            // 声明了但这一帧没看到，是明确的“不在”，不是看不清
            if (item.Tri == State.Absent) { return State.Fail; }
            seen = true;
        }

        // 出现过但看不清，不判存在也不判不存在，总之不选中分支，落到else兜底
        return seen ? State.Warn : State.Fail;
    }

    // 读数元素的数值与阈值比，读数缺失不算成立也不算不成立
    private static State NumericObservation(
        string signalId, double limit, IReadOnlyList<Observation> observations,
        Func<double, double, bool> compare)
    {
        bool seen = false;
        foreach (Observation item in observations)
        {
            if (!item.SignalId.Equals(signalId, StringComparison.Ordinal)) { continue; }
            if (item.Tri != State.Success) { seen = true; continue; }
            if (!double.TryParse(
                    item.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double actual))
            {
                seen = true;
                continue;
            }

            return compare(actual, limit) ? State.Success : State.Fail;
        }

        return seen ? State.Warn : State.Fail;
    }

    // source指ROI，任一来自该ROI的观测文本包含判据即成立
    // source为空表示全屏找锚点，不限定区域
    // 这块区域压根没进观测向量时答不知道，不能当“确定没有”
    private static State Contains(Predicate predicate, IReadOnlyList<Observation> observations)
    {
        string target = TextNormalizer.Match(predicate.Text);
        if (target.Length == 0) { return State.Warn; }

        bool wholeScreen = string.IsNullOrWhiteSpace(predicate.Source);
        bool seen = false;
        foreach (Observation item in observations)
        {
            if (!wholeScreen && !item.RoiId.Equals(predicate.Source, StringComparison.Ordinal)) { continue; }

            seen = true;
            if (item.Tri != State.Success) { continue; }
            if (TextNormalizer.Match(item.Value).Contains(target, StringComparison.Ordinal))
            {
                return State.Success;
            }
        }

        return seen ? State.Fail : State.Warn;
    }

    // 看不清或值不是数字都不判，避免拿错值走错分支，然后落到else兜底
    private static State Numeric(
        Predicate predicate, IReadOnlyList<Observation> observations, Func<double, double, bool> compare)
    {
        if (predicate.Value is not double limit) { return State.Warn; }

        foreach (Observation item in observations)
        {
            if (!item.SignalId.Equals(predicate.Source, StringComparison.Ordinal)) { continue; }
            if (item.Tri != State.Success) { return State.Warn; }
            if (!double.TryParse(item.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double actual))
            {
                return State.Warn;
            }

            return compare(actual, limit) ? State.Success : State.Fail;
        }

        return State.Warn;
    }
}
