using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Model;

// 故障与画面待定分开，设备坏了靠gap重试救不回来
public enum FailureCategory
{
    Fault,
    Gap
}

// 失败拍的同源快照，与那一拍的TraceEvent同时构造，不另写一份真相
// Code取自TraceEvent.Reason，Transition(settle/loop:id/exit)不产生本记录
// Recoverable=这一拍的失败是否被自救接住并继续跑
public sealed record FailureTick(
    string Code,
    FailureCategory Category,
    bool Recoverable,
    long Tick,
    string LoopId,
    string SignalId,
    State Assert);

// 分诊命中：Class/Signal/Action来自配置，Evidence是命中的确定性依据
public sealed record TriageHit(
    TriageClass Class,
    string Signal,
    string Action,
    string Evidence);

// 一次episode的失败汇总，供CLI/分诊/降级消费，流转不计入Failures
public sealed record FailureReport(
    bool Stopped,
    FailureTick? StopReason,
    IReadOnlyList<FailureTick> Failures,
    int Gaps,
    int RecalibrationsUsed,
    IReadOnlyList<TriageHit> Triage)
{
    public static FailureReport Empty =>
        new(false, null, [], 0, 0, []);
}
