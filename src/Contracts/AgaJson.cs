using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoGameAssistant.Contracts;

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(GameConfig))]
[JsonSerializable(typeof(CompilePlan))]
[JsonSerializable(typeof(BuildManifest))]
[JsonSerializable(typeof(TraceEvent))]
[JsonSerializable(typeof(List<TraceEvent>))]
[JsonSerializable(typeof(GapReport))]
[JsonSerializable(typeof(ReviewRequest))]
[JsonSerializable(typeof(VlmProfile))]
[JsonSerializable(typeof(NominationDraft))]
[JsonSerializable(typeof(PageActionPlan))]
[JsonSerializable(typeof(PageActionStep))]
[JsonSerializable(typeof(PlanPatch))]
public partial class AgaJsonContext : JsonSerializerContext
{
}

// 补丁落盘用缩进序列化，命名与忽略策略和AgaJsonContext保持一致
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(PageActionStep))]
public partial class AgaJsonIndentContext : JsonSerializerContext
{
}

// 契约字节校验仍由测试直连AgaJsonContext
public static class AgaJson
{
    public static GameConfig? ParseConfig(string text)
    {
        GameConfig? config = JsonSerializer.Deserialize(text, AgaJsonContext.Default.GameConfig);
        if (config?.Extra is not null)
        {
            string? unknown = config.Extra.Keys.FirstOrDefault(
                k => !k.StartsWith('_'));
            if (unknown is not null)
            {
                throw new JsonException($"未知配置字段: {unknown}");
            }
            ReadAcknowledged(config.Extra, config);
            config.Extra = null;
        }

        return config;
    }

    public static CompilePlan? ParsePlan(string text) =>
        JsonSerializer.Deserialize(
            PlanNormalizer.Normalize(ExtractJson(text)), AgaJsonContext.Default.CompilePlan);

    // 网页模型常带围栏或前后说明，取第一个{到最后一个}再解析
    private static string ExtractJson(string text)
    {
        string trimmed = text.Trim();
        int start = trimmed.IndexOf('{');
        int end = trimmed.LastIndexOf('}');
        return start >= 0 && end > start ? trimmed[start..(end + 1)] : trimmed;
    }

    public static NominationDraft? ParseNomination(string text) =>
        JsonSerializer.Deserialize(text, AgaJsonContext.Default.NominationDraft);

    public static PageActionPlan? ParsePageActionPlan(string text) =>
        JsonSerializer.Deserialize(text, AgaJsonContext.Default.PageActionPlan);

    public static PlanPatch? ParsePlanPatch(string text) =>
        JsonSerializer.Deserialize(text, AgaJsonContext.Default.PlanPatch);

    public static byte[] SerializeConfig(GameConfig config) =>
        JsonSerializer.SerializeToUtf8Bytes(config, AgaJsonContext.Default.GameConfig);

    public static byte[] SerializeManifest(BuildManifest manifest) =>
        JsonSerializer.SerializeToUtf8Bytes(manifest, AgaJsonContext.Default.BuildManifest);

    public static string SerializeTrace(TraceEvent traceEvent) =>
        JsonSerializer.Serialize(traceEvent, AgaJsonContext.Default.TraceEvent);

    public static TraceEvent? ParseTrace(string line) =>
        JsonSerializer.Deserialize(line, AgaJsonContext.Default.TraceEvent);

    private static void ReadAcknowledged(Dictionary<string, JsonElement> extra, GameConfig config)
    {
        if (!extra.TryGetValue("_schema_notes", out JsonElement notes)
            || notes.ValueKind != JsonValueKind.Object
            || !notes.TryGetProperty("_known_negative_expects", out JsonElement list))
        {
            return;
        }
        if (list.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("_schema_notes._known_negative_expects 必须是字符串数组");
        }
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new JsonException("_known_negative_expects 只能含字符串");
            }
            config.NegativeExpectAcknowledged.Add(item.GetString()!);
        }
    }
}
