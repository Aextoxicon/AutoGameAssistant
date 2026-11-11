namespace AutoGameAssistant.Contracts;

public enum GameGenre
{
    ActionRpg,
    Action,
    Arpg,
    Racing,
    Unknown
}

public enum InputBackend
{
    KeyboardMouse,
    Gamepad
}

public enum SemanticKind
{
    Bar,
    Flash,
    Icon,
    Text,
    Minimap,
    Modal,
    Button,
    Badge,
    Panel,
    ListItem,
    Readout,
    Unknown
}

public enum State
{
    Success,
    Warn,
    Fail,
    // 配置里声明了但这一帧没看到，与识别出错区分开
    Absent
}

public enum ExperienceStatus
{
    Hypothesis,
    Verified,
    Rejected
}

public enum ConfigOrigin
{
    Human,
    ModelExtract,
    ModelGenerated,
    SelfTrained,
    VlmGap
}

// 故障分型A~E，纯规则判定（见failure_policy.triage_rules），不是模型
public enum TriageClass
{
    A,
    B,
    C,
    D,
    E
}

// 单帧能判的由PredicateEvaluator按Op分发，数值类依赖跨tick状态交给TickLoop，尚无实现的Op求值为false
public enum PredicateOp
{
    OcrContains,
    HsvRange,
    DistanceLte,
    DistanceMonotonicDown,
    DisappearsWithinTicks,
    EnemyHpBar,
    ModalText,
    ProgressStall,
    EnemyHpDeltaLt,
    Sentinel,
    SceneFingerprintNew,
    SignalPresent,
    SignalAbsent
}

public enum RunState
{
    Running,
    Suspended,
    Fallback,
    Halted
}

public enum EventKind
{
    Tick,
    Assert,
    Branch,
    State,
    Gap,
    Episode,
    // 传感器健康位不成立，与画面待定的Gap分开计
    Health
}
