using System.Text.Json.Serialization;

namespace AutoGameAssistant.Contracts;

// 权重/mmproj/运行器/license/GBNF约束，NoCoords/NoActions/NoVerdict约束输出只描述“看见什么”
public sealed class VlmProfile
{
    public string Id { get; set; } = "";
    public string Model { get; set; } = "";
    public string Mmproj { get; set; } = "";
    public string Runtime { get; set; } = "";
    public string License { get; set; } = "";
    public string Grammar { get; set; } = "";
    public int MaxTokens { get; set; } = 256;
    public bool OnDemand { get; set; } = true;
    public bool NoCoords { get; set; } = true;
    public bool NoActions { get; set; } = true;
    public bool NoVerdict { get; set; } = true;
}

public static class VlmProfiles
{
    public static readonly VlmProfile Qwen3Vl2B = new()
    {
        Id = "qwen3-vl-2b",
        Model = "Qwen3-VL-2B-Instruct-Q4_K_M.gguf",
        Mmproj = "mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf",
        Runtime = "llama-server",
        License = "apache-2.0",
        Grammar = "gap_report.gbnf",
        MaxTokens = 256,
        OnDemand = true,
        NoCoords = true,
        NoActions = true,
        NoVerdict = true
    };
}

// 把ROI/OCR/trace证据打包送VLM，只看不判
public sealed class ReviewRequest
{
    public string Trigger { get; set; } = "";
    public string GameId { get; set; } = "";
    public List<string> RoiRefs { get; set; } = [];
    public List<string> OcrNearby { get; set; } = [];
    public List<string> AssertResults { get; set; } = [];
    public string TraceDiff { get; set; } = "";
    public bool ObservationOnly { get; set; } = true;
}

// 只描述屏幕上“看见了什么”（不输出坐标/动作/结论）
public sealed class GapReport
{
    public int SchemaVersion { get; set; } = 1;
    public string Trigger { get; set; } = "";
    public string GapFingerprint { get; set; } = "";
    public List<string> VisibleButUnmapped { get; set; } = [];
    public List<string> Mismatches { get; set; } = [];
    public List<string> UntrustedOnScreenText { get; set; } = [];
    public bool NoCoords { get; set; } = true;
    public bool NoActions { get; set; } = true;
    public bool NoVerdict { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter<ExperienceStatus>))]
    public ExperienceStatus Status { get; set; } = ExperienceStatus.Hypothesis;
}

