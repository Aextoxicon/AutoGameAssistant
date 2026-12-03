using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AutoGameAssistant.Contracts;

public sealed record NominationResult(
    NominationDraft? Draft,
    string RawText,
    string? Error);

// prompt→completions→choices[0].text→ParseNomination
// 依赖IModelServer可注入，真机用RealModelRuntime，单测用StubModelRuntime
public sealed class NominationClient
{
    public const string CompletionEndpoint = "/v1/completions";

    // 服务端--n-predict对completions端点不一定生效，请求体显式限长兜底
    public const int MaxTokens = 512;

    private readonly IModelServer _server;

    public NominationClient(IModelServer server) => _server = server;

    public async ValueTask<NominationResult> NominateAsync(
        string goal,
        string gameId,
        IReadOnlyList<string> screenTexts,
        CancellationToken ct = default)
    {
        string requestJson = BuildRequest(BuildPrompt(goal, screenTexts));
        string response;
        try
        {
            response = await _server.GenerateAsync(CompletionEndpoint, requestJson, ct);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException
            or ModelServerException)
        {
            return new NominationResult(null, "", $"模型请求失败: {e.Message}");
        }

        string? text = ExtractChoiceText(response);
        if (text is null)
        {
            return new NominationResult(null, response, "响应缺少 choices[0].text");
        }

        NominationDraft? draft;
        try
        {
            draft = AgaJson.ParseNomination(text);
        }
        catch (JsonException e)
        {
            return new NominationResult(null, text, $"薄提名JSON解析失败: {e.Message}");
        }

        if (draft is null)
        {
            return new NominationResult(null, text, "薄提名为空");
        }

        if (draft.SchemaVersion != 1)
        {
            return new NominationResult(null, text, $"薄提名schema版本不支持: {draft.SchemaVersion}");
        }

        // 上下文由调用方给定，不采信模型自填的goal/game_id
        draft.Goal = goal;
        draft.GameId = gameId;
        return new NominationResult(draft, text, null);
    }

    internal static string BuildPrompt(string goal, IReadOnlyList<string> screenTexts)
    {
        StringBuilder sb = new();
        sb.Append("你是游戏界面配置助手。根据目标和屏幕上识别到的文字，提名3到6个关键界面元素作为步骤。");
        sb.Append("anchor_text只能从屏幕文字列表中原样复制，不要改写或翻译，也不要从目标里造词，");
        sb.Append("目标只用来判断哪些按钮重要，列表里没有对应按钮就换一个或跳过该步。name用简短标识，");
        sb.Append("confidence用High表示文字明确可见、Low表示不确定，why用不超过10个字的短语。只输出紧凑JSON，不要多余空白。");
        sb.Append("\n\n目标：").Append(goal);
        sb.Append("\n屏幕文字：");
        foreach (string line in screenTexts)
        {
            sb.Append("\n- ").Append(line);
        }

        return sb.ToString();
    }

    internal static string BuildRequest(string prompt)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("prompt", prompt);
            writer.WriteNumber("temperature", 0);
            writer.WriteNumber("max_tokens", MaxTokens);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string? ExtractChoiceText(string response)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(response);
            JsonElement choices = doc.RootElement.GetProperty("choices");
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                return null;
            }

            JsonElement text = choices[0].GetProperty("text");
            return text.ValueKind == JsonValueKind.String ? text.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }
}
