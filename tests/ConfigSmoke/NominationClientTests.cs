using System.Text.Json;
using AutoGameAssistant.Contracts;
using Xunit;

namespace AutoGameAssistant.Tests;

public class NominationClientTests
{
    private const string DraftJson =
        "{\"schema_version\":1,\"game_id\":\"model_says_wrong\",\"goal\":\"model goal\"," +
        "\"steps\":[" +
        "{\"order\":1,\"name\":\"select game\",\"anchor_text\":\"SELECT GAME\"," +
        "\"confidence\":\"High\",\"why\":\"入口按钮\"}," +
        "{\"order\":2,\"name\":\"unlock banner\",\"anchor_text\":\"RACE COMPLETE\"," +
        "\"confidence\":\"Low\",\"why\":\"结算提示\"}]}";

    [Fact]
    public async Task Nominate_ParsesChoiceText_AndOverridesContext()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: Wrap(DraftJson)));
        var client = new NominationClient(server);

        NominationResult result = await client.NominateAsync(
            "real goal", "game:asphalt", ["SELECT GAME"]);

        Assert.Null(result.Error);
        Assert.NotNull(result.Draft);
        Assert.Equal("real goal", result.Draft.Goal);
        Assert.Equal("game:asphalt", result.Draft.GameId);
        Assert.Equal(2, result.Draft.Steps.Count);
        Assert.Equal(NominationConfidence.High, result.Draft.Steps[0].Confidence);
        Assert.Equal(DraftJson, result.RawText);
    }

    [Fact]
    public async Task Nominate_UsesCompletionEndpoint_AndBuildsPrompt()
    {
        var recorder = new RecordingRuntime(canned: Wrap(DraftJson));
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"), _ => recorder);
        var client = new NominationClient(server);

        await client.NominateAsync("跑完这局", "g", ["开始", "结算"]);

        Assert.Equal(NominationClient.CompletionEndpoint, recorder.Endpoint);
        using JsonDocument req = JsonDocument.Parse(recorder.Request!);
        string prompt = req.RootElement.GetProperty("prompt").GetString()!;
        Assert.Contains("跑完这局", prompt);
        Assert.Contains("- 开始", prompt);
        Assert.Contains("- 结算", prompt);
        Assert.Equal(0, req.RootElement.GetProperty("temperature").GetInt32());
        Assert.Equal(NominationClient.MaxTokens, req.RootElement.GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task Nominate_MissingChoice_ReturnsError()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: "{\"choices\":[]}"));
        var client = new NominationClient(server);

        NominationResult result = await client.NominateAsync("g", "g", []);

        Assert.Null(result.Draft);
        Assert.Contains("choices", result.Error);
    }

    [Fact]
    public async Task Nominate_UnsupportedSchemaVersion_ReturnsError()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: Wrap("{\"schema_version\":2}")));
        var client = new NominationClient(server);

        NominationResult result = await client.NominateAsync("g", "g", []);

        Assert.Null(result.Draft);
        Assert.Contains("schema版本", result.Error);
    }

    [Fact]
    public async Task Nominate_NonStringText_ReturnsMissingChoiceError()
    {
        var server = LocalModelServer.Spawn(
            ModelServerSpec.ForLlamaServer(18081, "m.gguf"),
            _ => new StubModelRuntime(canned: "{\"choices\":[{\"text\":123}]}"));
        var client = new NominationClient(server);

        NominationResult result = await client.NominateAsync("g", "g", []);

        Assert.Null(result.Draft);
        Assert.Contains("choices", result.Error);
    }

    private static string Wrap(string draftJson) =>
        JsonSerializer.Serialize(new { choices = new[] { new { text = draftJson } } });

    private sealed class RecordingRuntime : IModelRuntime
    {
        private readonly string _canned;
        public RecordingRuntime(string canned) => _canned = canned;

        public bool IsAlive => true;
        public string? Endpoint { get; private set; }
        public string? Request { get; private set; }

        public ValueTask<bool> HealthAsync(CancellationToken ct) => new(true);

        public ValueTask<string> GenerateAsync(
            string endpoint, string requestJson, CancellationToken ct)
        {
            Endpoint = endpoint;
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
