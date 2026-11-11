using System.Text.Json.Serialization;

namespace AutoGameAssistant.Contracts;

// 一帧trace记录：Tri=观测态Assert=断言结果MachineState=机器运行态三者类型都是State但含义不同
// Reason预留给分型原因，recalibration闭环靠它还原“这次为什么”
public sealed class TraceEvent
{
    public int SchemaVersion { get; set; } = 1;
    public long Tick { get; set; }
    public string LoopId { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<EventKind>))]
    public EventKind Kind { get; set; } = EventKind.Tick;
    public string? SignalId { get; set; }
    public string? Value { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter<State>))]
    public State Tri { get; set; } = State.Success;
    [JsonConverter(typeof(JsonStringEnumConverter<RunState>))]
    public RunState MachineState { get; set; } = RunState.Running;
    [JsonConverter(typeof(JsonStringEnumConverter<State>))]
    public State Assert { get; set; } = State.Success;
    public bool Asserted { get; set; } = true;

    // 本拍决策出的verb，空串表示本拍明确没决策
    public string Action { get; set; } = "";

    // 有动作时是否真的发出，没动作恒false
    public bool Sent { get; set; }
    public string? Reason { get; set; }
    public string ManifestHash { get; set; } = "";

    // 用到的整条观测向量，回放据此精确重建，不再靠主信号猜
    public List<TracedSignal> Signals { get; set; } = [];
}

// 单条信号的快照，值与三态都留，ROI留着回答“哪块区域给的”
public sealed class TracedSignal
{
    public string SignalId { get; set; } = "";
    public string RoiId { get; set; } = "";
    public string Value { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<State>))]
    public State Tri { get; set; } = State.Success;

    // 元素框[x,y,w,h]归一化坐标，点击类动作回放重算中心点
    public double[]? Box { get; set; }
}
