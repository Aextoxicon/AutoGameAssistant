using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core.Handlers;

// 动作后断言：吃分支自己的expect，没写则由调用方回落全局assert_after
// 谓词空等于这个动作没有验收标准，直接Fail硬停
// 谓词引用的信号不在本帧观测域里也是配置错，同样硬停
public static class Assert
{
    public static State CheckAfter(
        IReadOnlyList<Predicate> predicates, IReadOnlyList<Observation> observations)
    {
        if (predicates.Count == 0)
        {
            return State.Fail;
        }

        HashSet<string> domain = new(observations.Select(x => x.SignalId), StringComparer.Ordinal);
        State aggregate = State.Success;
        foreach (Predicate predicate in predicates)
        {
            bool presence = predicate.Op
                is PredicateOp.SignalPresent or PredicateOp.SignalAbsent;
            if (presence && !domain.Contains(predicate.Source))
            {
                return State.Fail;
            }

            State verdict = ObservationPredicate.Evaluate(predicate, observations);
            // 转场帧OCR抖动会把没读全翻成验收通过，降级Warn由gap阈值兜底
            // 只认目标界面成立的正向证据，与until写环时的思路一致
            bool negative = predicate.Negate ^ (predicate.Op == PredicateOp.SignalAbsent);
            if (verdict != State.Success || negative)
            {
                aggregate = State.Warn;
            }
        }

        return aggregate;
    }
}
