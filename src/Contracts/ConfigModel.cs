using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoGameAssistant.Contracts;

// 运行期只消费Loop+Action.Atomic.AssertAfter，其余为编译期/预留
public sealed class GameConfig
{
    public ConfigMeta Meta { get; set; } = new();
    public Provenance Provenance { get; set; } = new();
    public List<SemanticElement> SemanticTable { get; set; } = [];
    public List<PageDef> Pages { get; set; } = [];
    public CoordinateTable CoordinateTable { get; set; } = new();
    public ActionIr Action { get; set; } = new();
    public List<LoopDef> Loop { get; set; } = [];
    public FailurePolicy FailurePolicy { get; set; } = new();
    public List<ExperienceItem> Experience { get; set; } = [];

    // 承接_schema_notes这类下划线元字段，解析时只放行下划线键，其余未知键报错
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    // 运行时承接_known_negative_expects，不序列化，不进content_hash，只让--check跳过已登记位置
    [JsonIgnore]
    public List<string> NegativeExpectAcknowledged { get; set; } = [];
}

public sealed class ConfigMeta
{
    public int SchemaVersion { get; set; } = 1;
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<GameGenre>))]
    public GameGenre Genre { get; set; } = GameGenre.Unknown;
    public List<string> Namespace { get; set; } = [];
    [JsonConverter(typeof(JsonStringEnumConverter<InputBackend>))]
    public InputBackend Backend { get; set; } = InputBackend.KeyboardMouse;
    public bool UsesDefaultKeymap { get; set; } = true;
}

public sealed class Provenance
{
    public List<GuideSnapshot> GuideSnapshots { get; set; } = [];
    public List<FixtureRef> Fixtures { get; set; } = [];
    public List<string> GapReportRefs { get; set; } = [];
    public List<string> GoldenRefs { get; set; } = [];
    public string ReviewGate { get; set; } = "pending";
}

public sealed class GuideSnapshot
{
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string CapturedAt { get; set; } = "";
}

public sealed class FixtureRef
{
    public string Id { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string RoiRef { get; set; } = "";
}

// 页面签名用锚点组合识别当前页，required全部命中后optional只用于提高置信度
public sealed class PageDef
{
    public string Id { get; set; } = "";
    public List<PageAnchor> Anchors { get; set; } = [];
}

public sealed class PageAnchor
{
    public string Text { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Required { get; set; }
}

public sealed class SemanticElement
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<SemanticKind>))]
    public SemanticKind Kind { get; set; } = SemanticKind.Unknown;
    public Predicate? When { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter<State>))]
    public State State { get; set; } = State.Warn;
    [JsonConverter(typeof(JsonStringEnumConverter<ExperienceStatus>))]
    public ExperienceStatus Status { get; set; } = ExperienceStatus.Hypothesis;
    [JsonConverter(typeof(JsonStringEnumConverter<ConfigOrigin>))]
    public ConfigOrigin Origin { get; set; } = ConfigOrigin.Human;
    public int PassCount { get; set; }
    public int FailCount { get; set; }
    // 读数元素把ROI里的数字读成值，空表示这是普通锚点
    public ReadoutDef? Readout { get; set; }
}

// 把ROI里读到的数字变成可断言的数，pattern里的捕获组0即读数
public sealed class ReadoutDef
{
    // 默认取第一个数，带小数或千分位
    public string Pattern { get; set; } = @"[-+]?\d[\d,]*(?:\.\d+)?";
    public double Scale { get; set; } = 1;
    // 读数与上次相差超过此值才更新，滤掉OCR抖动
    public double Tol { get; set; } = 1;
}

public sealed class CoordinateTable
{
    public List<RoiDef> Rois { get; set; } = [];
    public List<SentinelDef> Sentinels { get; set; } = [];
    public OcrDef Ocr { get; set; } = new();
    public Dictionary<string, string> KeyMap { get; set; } = [];
    public MoveVecDef MoveVec { get; set; } = new();
    public List<string> EmbeddingRefs { get; set; } = [];
}

public sealed class RoiDef
{
    public string Id { get; set; } = "";
    public double[] Pct { get; set; } = [];
}

public sealed class SentinelDef
{
    public string Id { get; set; } = "";
    public string RoiRef { get; set; } = "";
    public double[] HsvMin { get; set; } = [];
    public double[] HsvMax { get; set; } = [];
    // ROI内落在hsv区间的像素占比不低于此值
    public double MinRatio { get; set; } = 0.01;
}

public sealed class OcrDef
{
    public string Lang { get; set; } = "zh-Hans";
    public bool RoiOnly { get; set; } = true;
    public string Engine { get; set; } = "simd";
}

public sealed class MoveVecDef
{
    public string Quantize { get; set; } = "8way";
    public int PwmMs { get; set; } = 16;
}

public sealed class ActionIr
{
    public List<VerbDef> Verbs { get; set; } = [];
    // 把verb+点击目标打包，loop按id调用，expect仍留分支
    public List<NamedActionDef> Actions { get; set; } = [];
    // 任意两击之间的物理最小间隔，局部值只能收紧不能放宽
    public int KeyIntervalMs { get; set; } = 50;
    // 同一动作两次触发的最小间隔，实际取值在下界之上再加[0,cooldown_jitter_ms]的随机量，写0即关闭冷却
    public int CooldownMs { get; set; } = 400;
    public int CooldownJitterMs { get; set; } = 400;
    public AtomicActionDef Atomic { get; set; } = new();
    public FailActionDef OnAssertFail { get; set; } = new();
    public string OnWarn { get; set; } = "suspend";
}

// 节流参数按动作各自的节奏配，值由编制期按实际游戏决定
public sealed class VerbDef
{
    public string Id { get; set; } = "";
    // 一次动作按几下，每次之间隔key_interval
    public int Burst { get; set; } = 1;
    // 为空则用action层缺省，写了只会更严格
    public int? KeyIntervalMs { get; set; }
    // 两个冷却字段任一非空即本动作独立，未写的那个按0算，都为空则整组继承action层
    public int? CooldownMs { get; set; }
    public int? CooldownJitterMs { get; set; }
}

// 具名动作打包verb与点击目标，分支do填本id即可，留空的点击目标表示只发键
public sealed class NamedActionDef
{
    public string Id { get; set; } = "";
    public string Verb { get; set; } = "";
    public string ClickTarget { get; set; } = "";
}

public sealed class AtomicActionDef
{
    public int MaxMs { get; set; } = 80;
    public List<Predicate> AssertBefore { get; set; } = [];
    public List<Predicate> AssertAfter { get; set; } = [];
}

public sealed class FailActionDef
{
    // 立刻挂起，或按failure_policy.fallback_defensive跳安全环自救
    public const string SuspendNow = "suspend";
    public const string FallbackDefensive = "fallback_defensive";

    public string Immediate { get; set; } = FallbackDefensive;
    public string Flag { get; set; } = "review_needed";
}

// 终止条件until+守卫guards+分支表branches，运行期只查表不重算
public sealed class LoopDef
{
    public string Id { get; set; } = "";
    // 退出整个流程的条件，空表示本环没有终态，靠next串联与max_ticks兜底
    public Predicate? Until { get; set; }
    public List<Predicate> Guards { get; set; } = [];
    public ProgressDef? Progress { get; set; }
    public List<BranchDef> Branches { get; set; } = [];
    public string OnTableMiss { get; set; } = "suspend";
    public int MaxTicks { get; set; } = 600;
    // 跳进本环后先空转几拍，界面过场期间不该按旧画面决策
    public int EnterSettleTicks { get; set; } = 1;
    [JsonConverter(typeof(JsonStringEnumConverter<ExperienceStatus>))]
    public ExperienceStatus Status { get; set; } = ExperienceStatus.Hypothesis;
}

public sealed class ProgressDef
{
    [JsonConverter(typeof(JsonStringEnumConverter<PredicateOp>))]
    public PredicateOp Expect { get; set; } = PredicateOp.DistanceMonotonicDown;
    public int WindowTicks { get; set; } = 3;
    public double Tol { get; set; } = 2;
}

public sealed class BranchDef
{
    public string When { get; set; } = "";
    public Predicate? Guard { get; set; }
    // 命中本分支时执行的动作id，空则沿用move_vec
    public string Do { get; set; } = "";
    // 指向语义元素id，命中时点该元素框中心，空则本分支不产生点击
    public string ClickTarget { get; set; } = "";
    // 伺服信号元素id，非空时用该哨兵质心折算动作方向Dx/Dy
    public string ServoSignal { get; set; } = "";
    // 本分支动作发出后下一帧该看到的结果，空则回落action.atomic.assert_after
    public List<Predicate> Expect { get; set; } = [];
    public string Next { get; set; } = "";
}

public sealed class FailurePolicy
{
    public List<string> ErrorCodes { get; set; } = [];
    public List<TriageRule> TriageRules { get; set; } = [];
    public EscalationDef Escalation { get; set; } = new();
    public string FallbackDefensive { get; set; } = "withdraw";
}

public sealed class TriageRule
{
    [JsonConverter(typeof(JsonStringEnumConverter<TriageClass>))]
    public TriageClass Class { get; set; } = TriageClass.A;
    public string Signal { get; set; } = "";
    public string Action { get; set; } = "";
}

// 分诊判据与处置动作的合法取值，配置校验与运行期判定共用单一来源
public static class TriageCatalog
{
    public const string ReplaySignal = "text_replay_reproducible";
    public const string CoverageSignal = "ocr_coverage_drop";
    public const string FixIrAction = "fix_ir";
    public const string GapReviewAction = "async_gap_review";
    public static readonly string[] Signals = [ReplaySignal, CoverageSignal];
    public static readonly string[] Actions = [FixIrAction, GapReviewAction];
    public static readonly TriageClass[] ImplementedClasses = [TriageClass.A, TriageClass.B];
}

// MaxPerEpisode=每episode重标定总额度ConsecutiveGapThreshold=连续几次看不准才触发
public sealed class EscalationDef
{
    public string DedupBy { get; set; } = "gap_fingerprint";
    public int MaxPerEpisode { get; set; } = 3;
    public int ConsecutiveGapThreshold { get; set; } = 3;
    public double CircuitBreakFailRate { get; set; } = 0.3;
}

public sealed class ExperienceItem
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<ExperienceStatus>))]
    public ExperienceStatus Status { get; set; } = ExperienceStatus.Hypothesis;
    [JsonConverter(typeof(JsonStringEnumConverter<ConfigOrigin>))]
    public ConfigOrigin Origin { get; set; } = ConfigOrigin.Human;
    public int PassCount { get; set; }
    public int FailCount { get; set; }
    public string ContentHash { get; set; } = "";
    public string ParentHash { get; set; } = "";
    public List<string> EvidenceRefs { get; set; } = [];
}

// Source按Op指向信号，ROI或哨兵，Text是文本判据，Value是数值判据
public sealed class Predicate
{
    [JsonConverter(typeof(JsonStringEnumConverter<PredicateOp>))]
    public PredicateOp Op { get; set; } = PredicateOp.SignalPresent;
    public string Source { get; set; } = "";
    public string Text { get; set; } = "";
    public double? Value { get; set; }
    public int? WindowTicks { get; set; }
    public double? Tol { get; set; }
    public bool Negate { get; set; }
}

public sealed class BuildManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string GameId { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string ParentHash { get; set; } = "";
    public int VerifiedElements { get; set; }
    public int VerifiedLoops { get; set; }
    public int VerifiedExperiences { get; set; }
    public int ExcludedHypotheses { get; set; }
    public string CompileTimeUtc { get; set; } = "";
}
