using System.Text;
using System.Text.Json;

namespace AutoGameAssistant.Contracts;

// 只答按哪个动作/点哪行文字，其余不在它思考范围内
// AnchorText为空串表示这步只按键不点
public sealed record StepChoice(string Verb, string AnchorText);

public sealed record StepResult(StepChoice? Choice, string Error, string RawText);

public sealed class StepClient
{
    public const string CompletionEndpoint = "/v1/completions";

    // 单步答案只有两个字段，几百token足够
    public const int MaxTokens = 64;

    private readonly IModelServer _server;

    public StepClient(IModelServer server) => _server = server;

    public StepResult Ask(string goal, IReadOnlyList<string> lines, IReadOnlyList<string> verbs)
    {
        string request = BuildRequest(
            BuildPrompt(goal, lines, verbs), StepGrammar.Build(verbs, lines));
        string response;
        try
        {
            response = _server.GenerateAsync(CompletionEndpoint, request).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException
            or ModelServerException or IOException)
        {
            return new StepResult(null, $"模型请求失败: {e.Message}", "");
        }

        string? text = NominationClient.ExtractChoiceText(response);
        if (text is null)
        {
            return new StepResult(null, "响应缺少 choices[0].text", response);
        }

        if (!TryParse(text, out StepChoice? choice, out string error))
        {
            return new StepResult(null, error, text);
        }

        if (!verbs.Contains(choice!.Verb, StringComparer.Ordinal))
        {
            return new StepResult(null, $"动作 {choice.Verb} 不在可选动作里（{string.Join("/", verbs)}）", text);
        }

        // anchor必须是本帧可锚行之一，空串表示这一步只按键不点
        if (choice.AnchorText.Length > 0
            && !StepGrammar.UsableLines(lines).Contains(choice.AnchorText, StringComparer.Ordinal))
        {
            return new StepResult(null, $"锚点{choice.AnchorText}不在本帧可用行里", text);
        }

        return new StepResult(choice, "", text);
    }

    internal static string BuildPrompt(string goal, IReadOnlyList<string> lines, IReadOnlyList<string> verbs)
    {
        StringBuilder sb = new();
        sb.Append("你是游戏操作助手。只回答当前这一步该做什么：按一个动作键，或者点屏幕上的某一行文字。");
        sb.Append("不要规划后续步骤，不要改写行文字，不要解释。");
        sb.Append($"可选动作：{string.Join("/", verbs)}。");
        sb.Append("anchor填屏幕行文字（从编号列表里原样复制），只想按键不点任何文字时anchor填空串。");
        sb.Append("\n\n目标：").Append(goal);
        sb.Append("\n当前画面：");
        for (int i = 0; i < lines.Count; i++)
        {
            sb.Append($"\n{i + 1}. {lines[i]}");
        }

        return sb.ToString();
    }

    internal static string BuildRequest(string prompt, string grammar)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("prompt", prompt);
            writer.WriteString("grammar", grammar);
            writer.WriteNumber("temperature", 0);
            writer.WriteNumber("max_tokens", MaxTokens);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static bool TryParse(string text, out StepChoice? choice, out string error)
    {
        choice = null;
        error = "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("verb", out JsonElement verb) || verb.ValueKind != JsonValueKind.String)
            {
                error = "答案缺少 verb";
                return false;
            }

            if (!root.TryGetProperty("anchor", out JsonElement anchor) || anchor.ValueKind != JsonValueKind.String)
            {
                error = "答案缺少 anchor";
                return false;
            }

            choice = new StepChoice(verb.GetString() ?? "", anchor.GetString() ?? "");
            return true;
        }
        catch (JsonException e)
        {
            error = $"答案不是合法JSON: {e.Message}";
            return false;
        }
    }
}
