using System.Collections.Generic;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Model;

// 运行期会话态：一个episode内的累积状态，recalibration闭环的载体
public sealed class SessionState
{
    public int ConsecutiveGapThreshold { get; }
    public int RecalibrationBudget { get; }
    public int RetryBudget { get; }

    private int _consecutiveGapCount;
    private int _recalibrationUsed;
    private int _retryUsed;
    private readonly HashSet<string> _seenGapFingerprints = new();

    private readonly Queue<string> _pendingGaps = new();

    public int ConsecutiveGapCount => _consecutiveGapCount;
    public int RecalibrationUsed => _recalibrationUsed;
    public bool RecalibrationBudgetExhausted => _recalibrationUsed >= RecalibrationBudget;
    public int RetryUsed => _retryUsed;
    public bool RetryBudgetExhausted => _retryUsed >= RetryBudget;
    public IReadOnlyCollection<string> PendingGaps => _pendingGaps;

    public SessionState(int consecutiveGapThreshold, int recalibrationBudget, int retryBudget = 1)
    {
        ConsecutiveGapThreshold = consecutiveGapThreshold;
        RecalibrationBudget = recalibrationBudget;
        RetryBudget = retryBudget;
    }

    public static SessionState FromEscalation(EscalationDef escalation, int retryBudget = 1) =>
        new(escalation.ConsecutiveGapThreshold, escalation.MaxPerEpisode, retryBudget);

    // 一次gap事件：连续计数+1，指纹入去重集，达到连续阈值返回true
    public bool RecordGap(string fingerprint)
    {
        _consecutiveGapCount++;
        _seenGapFingerprints.Add(fingerprint);
        return _consecutiveGapCount >= ConsecutiveGapThreshold;
    }

    // 一次gap被成功解决，连续计数归零
    public void ResolveGap() => _consecutiveGapCount = 0;

    // 消耗一次重标定预算，预算内返回true
    public bool TryConsumeRecalibration()
    {
        if (RecalibrationBudgetExhausted)
        {
            return false;
        }
        _recalibrationUsed++;
        return true;
    }

    // 同一gap不重复触发recalibration
    public bool IsKnownGap(string fingerprint) => _seenGapFingerprints.Contains(fingerprint);

    // 消耗一次失败自救额度，预算内返回true
    public bool TryConsumeRetry()
    {
        if (RetryBudgetExhausted)
        {
            return false;
        }

        _retryUsed++;
        return true;
    }

    // 已在队列的指纹不重复入队
    public bool EnqueueGap(string fingerprint)
    {
        if (_pendingGaps.Contains(fingerprint))
        {
            return false;
        }

        _pendingGaps.Enqueue(fingerprint);
        return true;
    }

    public bool TryDequeueGap(out string fingerprint)
    {
        if (_pendingGaps.Count == 0)
        {
            fingerprint = "";
            return false;
        }

        fingerprint = _pendingGaps.Dequeue();
        return true;
    }
}
