using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core.Model;

// 信号ID+值+三态（看清没看清）+出处ROI，元素类信号靠RoiId回答“这块区域看到了什么”
public readonly record struct Observation(string SignalId, string Value, State Tri, string RoiId = "");

// 动作代号+按住时长(ms)+一次按几下，连击的实际等待由输入后端执行
// ClickX/ClickY是客户区归一化坐标(0~1)，非空表示本动作为鼠标左键点击该位置
// Dx/Dy是视觉伺服方向(-1~1)，配合move_vec/MouseMove等verb使用
public readonly record struct ActionIntent(
    string Verb, int HoldMs, int Burst = 1, double? ClickX = null, double? ClickY = null,
    double Dx = 0, double Dy = 0)
{
    public bool IsClick => ClickX is not null && ClickY is not null;
}

// 一次episode的运行上下文，所有依赖在此注入（测试可换桩）
public sealed class EpisodeContext
{
    public GameConfig Config { get; init; } = new();
    public BuildManifest Manifest { get; init; } = new();
    public IFrameSource Frames { get; init; } = new FakeFrameSource();
    public IDetectorChain Detectors { get; init; } = new DetectorChain();
    public IActionSink Actions { get; init; } = new RecordingActionSink();
    public ITraceSink Trace { get; init; } = new NullTraceSink();
    public SessionState Session { get; init; } = new SessionState(3, 3);
    // 显式指定的起始环，空则回退到第一条verified，编译产物全Hypothesis时靠它跑起来
    public string LoopId { get; init; } = "";
}

public sealed record EpisodeResult(
    long Ticks,
    int Actions,
    bool Suspended,
    IReadOnlyList<TraceEvent> Events,
    FailureReport Failure);
