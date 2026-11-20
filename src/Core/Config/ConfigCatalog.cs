using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public sealed record ConfigItem(
    string Path,
    string Type,
    ConfigOrigin Owner,
    bool Required,
    string Default,
    string Purpose);

public static class ConfigCatalog
{
    public static IReadOnlyList<ConfigItem> Items { get; } =
    [
        new("meta.schema_version", "int", ConfigOrigin.Human, true, "1", "契约版本，升级时用于兼容旧经验"),
        new("meta.game_id", "string", ConfigOrigin.Human, true, "urn:autogame:game:<id>", "游戏唯一标识，命名空间与经验隔离都靠它"),
        new("meta.game_name", "string", ConfigOrigin.Human, true, "", "游戏名，供攻略检索与人工审阅"),
        new("meta.genre", "enum", ConfigOrigin.Human, true, "ActionRpg", "游戏类型，决定默认 loop 骨架"),
        new("meta.namespace", "string[]", ConfigOrigin.Human, true, "[generic, game:<id>]", "两层命名空间，防跨游戏串味"),
        new("meta.backend", "enum", ConfigOrigin.Human, true, "KeyboardMouse", "输入后端，会话启动定死后不切换"),
        new("meta.uses_default_keymap", "bool", ConfigOrigin.Human, true, "true", "声明框架使用游戏默认键位"),
        new("provenance.guide_snapshots", "snapshot[]", ConfigOrigin.ModelExtract, false, "[]", "攻略链接快照与 SHA256，模型提取必须带出处"),
        new("provenance.fixtures", "fixture[]", ConfigOrigin.Human, false, "[]", "图例样本，只用于离线标定哨兵阈值"),
        new("provenance.gap_report_refs", "string[]", ConfigOrigin.VlmGap, false, "[]", "VLM gap 摘要引用，audit 用"),
        new("provenance.golden_refs", "string[]", ConfigOrigin.Human, false, "[]", "golden 回归用例引用"),
        new("provenance.review_gate", "string", ConfigOrigin.Human, false, "pending", "review gate 状态"),
        new("semantic_table[]", "element[]", ConfigOrigin.ModelExtract, true, "[]", "元素表，无坐标字段，可安全交给文本模型"),
        new("semantic_table[].id", "string", ConfigOrigin.ModelExtract, true, "", "元素 ID，断言与分支的引用键"),
        new("semantic_table[].label", "string", ConfigOrigin.ModelExtract, true, "", "语义标签，模型提名"),
        new("semantic_table[].when", "predicate", ConfigOrigin.ModelExtract, false, "null", "判定条件，只允许枚举 op"),
        new("semantic_table[].status", "enum", ConfigOrigin.SelfTrained, true, "Hypothesis", "hypothesis 不进 build"),
        new("semantic_table[].origin", "enum", ConfigOrigin.SelfTrained, true, "Human", "来源标记，审计用"),
        new("semantic_table[].pass_count", "int", ConfigOrigin.SelfTrained, false, "0", "assert_after 连续通过计数，晋升门槛 5"),
        new("pages[]", "page[]", ConfigOrigin.ModelExtract, false, "[]", "页面签名，required锚点全部命中后optional锚点提高置信度"),
        new("pages[].id", "string", ConfigOrigin.ModelExtract, true, "", "页面唯一标识，供路径图引用"),
        new("pages[].anchors", "anchor[]", ConfigOrigin.ModelExtract, true, "[]", "OCR文字锚点，source为空表示全屏，否则限定ROI"),
        new("pages[].anchors[].text", "string", ConfigOrigin.ModelExtract, true, "", "页面专属文字，优先选标题或唯一操作"),
        new("pages[].anchors[].source", "string", ConfigOrigin.ModelExtract, false, "", "ROI引用，空表示全屏"),
        new("pages[].anchors[].required", "bool", ConfigOrigin.ModelExtract, true, "true", "是否必须命中，每页至少一个"),
        new("coordinate_table.rois[]", "roi[]", ConfigOrigin.Human, true, "[]", "ROI 百分比 [x,y,w,h]，框架私有"),
        new("coordinate_table.sentinels[]", "sentinel[]", ConfigOrigin.Human, false, "[]", "HSV 哨兵阈值，图例离线标定产物"),
        new("coordinate_table.ocr", "ocr", ConfigOrigin.Human, true, "zh-Hans/simd", "OCR 语言、roi_only 与引擎开关，默认 simd，winocr 为兼容模式"),
        new("coordinate_table.key_map", "map<string,string>", ConfigOrigin.Human, true, "{}", "verb 到键位的映射，人写死"),
        new("coordinate_table.move_vec", "move_vec", ConfigOrigin.Human, true, "8way/16ms", "8 向量化与 PWM 点按时长"),
        new("coordinate_table.embedding_refs", "string[]", ConfigOrigin.ModelExtract, false, "[]", "图标与纹理的离线近邻索引引用"),
        new("action.verbs", "verb[]", ConfigOrigin.Human, true, "[]", "动作清单，每项含id以及burst/节流节奏，模型不能新增"),
        new("action.actions", "named_action[]", ConfigOrigin.ModelExtract, true, "[]", "游戏专属具名动作，打包verb+点击目标供loop按id调用"),
        new("action.key_interval_ms", "int", ConfigOrigin.Human, true, "50", "任意两击的物理最小间隔，动作局部只能收紧"),
        new("action.cooldown_ms", "int", ConfigOrigin.Human, true, "400", "同一动作重复触发的间隔下界，写0即关闭冷却"),
        new("action.cooldown_jitter_ms", "int", ConfigOrigin.Human, true, "400", "下界之上叠加的随机量，实际间隔为cooldown_ms加[0,该值]"),
        new("action.atomic", "atomic", ConfigOrigin.Human, true, "max_ms=80", "原子动作上限与 assert_before/after"),
        new("action.on_assert_fail", "fail_action", ConfigOrigin.Human, true, "fallback_defensive", "断言失败立即兜底"),
        new("action.on_warn", "string", ConfigOrigin.Human, true, "suspend", "三态中的 WARN 一律挂起"),
        new("loop[]", "loop[]", ConfigOrigin.ModelGenerated, true, "[]", "预编译分支表，运行期只查表"),
        new("loop[].until", "predicate", ConfigOrigin.ModelGenerated, true, "", "loop 终止条件"),
        new("loop[].guards", "predicate[]", ConfigOrigin.ModelGenerated, false, "[]", "进入分支前的守卫"),
        new("loop[].progress", "progress", ConfigOrigin.SelfTrained, false, "null", "单调性期望与 stall 检测窗口"),
        new("loop[].branches", "branch[]", ConfigOrigin.ModelGenerated, true, "[]", "分支表必须有 else，do 引用已声明的 verb"),
        new("loop[].status", "enum", ConfigOrigin.SelfTrained, true, "Hypothesis", "只有 verified 进 build"),
        new("failure_policy.error_codes", "string[]", ConfigOrigin.Human, true, "[]", "设备异常错误码表"),
        new("failure_policy.triage_rules", "triage[]", ConfigOrigin.Human, true, "[]", "A~E 纯规则分型判据，不是模型"),
        new("failure_policy.escalation", "escalation", ConfigOrigin.Human, true, "", "去重、次数上限、失败率熔断"),
        new("failure_policy.fallback_defensive", "string", ConfigOrigin.Human, true, "withdraw", "防御性兜底动作"),
        new("experience[]", "experience[]", ConfigOrigin.SelfTrained, false, "[]", "唯一被训练的实体，纯符号"),
        new("experience[].status", "enum", ConfigOrigin.SelfTrained, true, "Hypothesis", "hypothesis → verified 的状态迁移"),
        new("experience[].origin", "enum", ConfigOrigin.SelfTrained, true, "Human", "来源，模型只有提名权"),
        new("experience[].content_hash", "string", ConfigOrigin.SelfTrained, false, "", "内容 hash，verified 必填"),
        new("experience[].parent_hash", "string", ConfigOrigin.SelfTrained, false, "", "父版本，用于秒回滚"),
        new("experience[].evidence_refs", "string[]", ConfigOrigin.SelfTrained, false, "[]", "assert_after 证据引用")
    ];

    public static string OwnerLabel(ConfigOrigin origin) => origin switch
    {
        ConfigOrigin.Human => "需要人写",
        ConfigOrigin.ModelExtract => "模型提取",
        ConfigOrigin.ModelGenerated => "模型生成",
        ConfigOrigin.SelfTrained => "框架自学",
        ConfigOrigin.VlmGap => "VLM补缺",
        _ => origin.ToString()
    };
}
