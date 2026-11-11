namespace AutoGameAssistant.Contracts;

// keep_*做减法，add_*做加法，loops定拼接顺序
// 加法项复用配置契约类型，编译期强制归零验证态
public sealed class CompilePlan
{
    public List<string> KeepElements { get; set; } = [];
    public List<string> KeepSentinels { get; set; } = [];
    public List<string> KeepRois { get; set; } = [];
    public List<string> Loops { get; set; } = [];
    public List<RoiDef> AddRois { get; set; } = [];
    public List<SentinelDef> AddSentinels { get; set; } = [];
    public List<SemanticElement> AddElements { get; set; } = [];
    public List<NamedActionDef> AddActions { get; set; } = [];
    public List<LoopDef> AddLoops { get; set; } = [];
}
