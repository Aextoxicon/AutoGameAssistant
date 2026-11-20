using System.Text.Json;
using AutoGameAssistant.Contracts;
using Xunit;

namespace AutoGameAssistant.Tests;

// 只答动作与锚点文字，越界的动作与锚点一律不收
public class StepClientTests
{
    private static readonly string[] Verbs = ["confirm", "cancel", "dodge"];

    [Fact]
    public void Ask_ParsesVerbAndAnchor()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: Wrap("{\"verb\":\"confirm\",\"anchor\":\"排行榜\"}")));
        var client = new StepClient(server);

        StepResult result = client.Ask("点击做好准备", ["做好准备", "排行榜"], Verbs);

        Assert.Equal("", result.Error);
        Assert.NotNull(result.Choice);
        Assert.Equal("confirm", result.Choice!.Verb);
        Assert.Equal("排行榜", result.Choice.AnchorText);
    }

    [Fact]
    public void Ask_RejectsUnknownVerb()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: Wrap("{\"verb\":\"fly\",\"anchor\":\"做好准备\"}")));
        var client = new StepClient(server);

        StepResult result = client.Ask("g", ["做好准备"], Verbs);

        Assert.Null(result.Choice);
        Assert.Contains("不在可选动作里", result.Error);
    }

    [Fact]
    public void Ask_RejectsAnchorNotOnScreen()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: Wrap("{\"verb\":\"confirm\",\"anchor\":\"不存在的行\"}")));
        var client = new StepClient(server);

        StepResult result = client.Ask("g", ["做好准备"], Verbs);

        Assert.Null(result.Choice);
        Assert.Contains("不在本帧可用行里", result.Error);
    }

    [Fact]
    public void AcceptsEmptyAnchorForKeyOnlyStep()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: Wrap("{\"verb\":\"dodge\",\"anchor\":\"\"}")));
        var client = new StepClient(server);

        StepResult result = client.Ask("g", ["做好准备"], Verbs);

        Assert.NotNull(result.Choice);
        Assert.Equal("", result.Choice!.AnchorText);
    }

    [Fact]
    public void Ask_MalformedJson_ReturnsError()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: Wrap("not json")));
        var client = new StepClient(server);

        StepResult result = client.Ask("g", ["做好准备"], Verbs);

        Assert.Null(result.Choice);
        Assert.Contains("JSON", result.Error);
    }

    [Fact]
    public void Ask_PromptCarriesNumberedLines()
    {
        var recorder = new RecordingRuntime(canned: Wrap("{\"verb\":\"confirm\",\"anchor\":\"做好准备\"}"));
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"), _ => recorder);
        var client = new StepClient(server);

        client.Ask("点击做好准备", ["做好准备", "排行榜"], Verbs);

        using JsonDocument req = JsonDocument.Parse(recorder.Request!);
        string prompt = req.RootElement.GetProperty("prompt").GetString()!;
        Assert.Contains("点击做好准备", prompt);
        Assert.Contains("1. 做好准备", prompt);
        Assert.Contains("2. 排行榜", prompt);
        Assert.Equal(StepClient.MaxTokens, req.RootElement.GetProperty("max_tokens").GetInt32());
        // grammar随请求下发，anchor枚举本帧可用行（含空串=只按键），verb候选带转义引号
        string grammar = req.RootElement.GetProperty("grammar").GetString()!;
        Assert.Contains("\\\"confirm\\\"", grammar);
        Assert.Contains("anchor ::= \"\\\"\\\"\" | \"\\\"做好准备\\\"\" | \"\\\"排行榜\\\"\"", grammar);
    }

    private static string Wrap(string answerJson) =>
        JsonSerializer.Serialize(new { choices = new[] { new { text = answerJson } } });

    private sealed class RecordingRuntime : IModelRuntime
    {
        private readonly string _canned;
        public RecordingRuntime(string canned) => _canned = canned;

        public bool IsAlive => true;
        public string? Request { get; private set; }

        public ValueTask<bool> HealthAsync(CancellationToken ct) => new(true);

        public ValueTask<string> GenerateAsync(
            string endpoint, string requestJson, CancellationToken ct)
        {
            Request = requestJson;
            return new(_canned);
        }

        public void Kill()
        {
        }

        public void Dispose()
        {
        }
    }
}
