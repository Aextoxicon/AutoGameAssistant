using System.Text.Json.Serialization;

namespace AutoGameAssistant.Contracts;

// 只给命名/锚点/置信度，坐标与环由框架补
public sealed class NominationDraft
{
    public int SchemaVersion { get; set; } = 1;
    public string GameId { get; set; } = "";
    public string Goal { get; set; } = "";
    public List<NominationStep> Steps { get; set; } = [];
}

public sealed class NominationStep
{
    public int Order { get; set; }
    public string Name { get; set; } = "";
    public string AnchorText { get; set; } = "";
    // 缺省confirm沿用旧行为，loop为空表示与前后同环
    public string Verb { get; set; } = "confirm";
    public string Loop { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<NominationConfidence>))]
    public NominationConfidence Confidence { get; set; } = NominationConfidence.Low;
    public string Why { get; set; } = "";
}

public enum NominationConfidence
{
    Low,
    High
}

// 可直接编译的plan，加上画面上没找到的锚点
public sealed record NominationTranslation(
    CompilePlan Plan,
    IReadOnlyList<UnresolvedAnchor> Unresolved);

// 画面上没有OCR匹配的锚点，高置信度缺锚更该打回重提
public sealed record UnresolvedAnchor(
    int Order, string Name, string AnchorText, NominationConfidence Confidence);
