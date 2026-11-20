using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Tooling.Exec.Llm;
using Xunit;

namespace AutoGameAssistant.Tests;

public class NominationConfigTests
{
    [Fact]
    public void ParseNomination_ReadsThinSchema()
    {
        const string json = """
            {"schema_version":1,"game_id":"game:asphalt","goal":"进入生涯界面看到解锁横幅","steps":[{"order":1,"name":"career_button","anchor_text":"进行生涯模式","confidence":"Low","why":"入口按钮"},{"order":2,"name":"unlock_banner","anchor_text":"保证解锁","confidence":"High","why":"终点锚点"}]}
            """;

        NominationDraft? draft = AgaJson.ParseNomination(json);

        Assert.NotNull(draft);
        Assert.Equal(1, draft.SchemaVersion);
        Assert.Equal("game:asphalt", draft.GameId);
        Assert.Equal(2, draft.Steps.Count);
        Assert.Equal(1, draft.Steps[0].Order);
        Assert.Equal(NominationConfidence.Low, draft.Steps[0].Confidence);
        Assert.Equal(NominationConfidence.High, draft.Steps[1].Confidence);
    }

    [Fact]
    public void ParseNomination_ReadsVerbAndLoop()
    {
        const string json = """
            {"schema_version":1,"game_id":"g","goal":"x","steps":[{"order":1,"name":"n","anchor_text":"a","verb":"dodge","loop":"enter"}]}
            """;

        NominationDraft? draft = AgaJson.ParseNomination(json);

        Assert.NotNull(draft);
        Assert.Equal("dodge", draft.Steps[0].Verb);
        Assert.Equal("enter", draft.Steps[0].Loop);
    }

    [Fact]
    public void ParseNomination_DefaultsVerbToConfirm()
    {
        const string json = """
            {"schema_version":1,"game_id":"g","goal":"x","steps":[{"order":1,"name":"n","anchor_text":"a"}]}
            """;

        NominationDraft? draft = AgaJson.ParseNomination(json);

        Assert.NotNull(draft);
        Assert.Equal("confirm", draft.Steps[0].Verb);
        Assert.Equal("", draft.Steps[0].Loop);
    }

    [Fact]
    public void ParseNomination_RejectsUnknownField()
    {
        const string json = """
            {"schema_version":1,"game_id":"g","goal":"x","steps":[],"pct":0.5}
            """;
        Assert.Throws<JsonException>(() => AgaJson.ParseNomination(json));
    }

    [Fact]
    public void ParseNomination_RejectsOutOfRangeConfidence()
    {
        const string json = """
            {"schema_version":1,"game_id":"g","goal":"x","steps":[{"order":1,"name":"n","anchor_text":"a","confidence":"Certain"}]}
            """;
        Assert.Throws<JsonException>(() => AgaJson.ParseNomination(json));
    }

    [Fact]
    public void Qwen06B_Spec_UsesCtx2048AndPureCpu()
    {
        ModelServerSpec spec = LocalLlmSpecs.Qwen06B("models");

        Assert.Contains(LocalLlmSpecs.ModelFile, spec.Arguments);
        Assert.Contains("--ctx-size 2048", spec.Arguments);
        Assert.Contains("--n-gpu-layers 0", spec.Arguments);
        Assert.Contains("action.gbnf", spec.Arguments);
    }

    [Fact]
    public void ParseNomination_AcceptsRealModelOutput()
    {
        string json = File.ReadAllText(FindRepoFile("tests/ConfigSmoke/nomination_fixture.json"));

        NominationDraft? draft = AgaJson.ParseNomination(json);

        Assert.NotNull(draft);
        Assert.Equal(1, draft.SchemaVersion);
        Assert.Equal(6, draft.Steps.Count);
        Assert.All(draft.Steps, s => Assert.True(s.Confidence is NominationConfidence.Low or NominationConfidence.High));
    }

    [Fact]
    public void LlamaServerLocator_KeepsExplicitPath()
    {
        string path = Path.Combine("some", "dir", "llama-server.exe");

        Assert.Equal(path, LlamaServerLocator.Resolve(path));
    }

    [Fact]
    public void Qwen06B_ResolvesExeFromWingetOrPath()
    {
        ModelServerSpec spec = LocalLlmSpecs.Qwen06B("models");

        Assert.True(File.Exists(spec.ExePath), $"llama-server 未找到: {spec.ExePath}");
        Assert.EndsWith("llama-server.exe", spec.ExePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ForLlamaServer_WithoutOptionalArgs_KeepsOldArguments()
    {
        ModelServerSpec spec = ModelServerSpec.ForLlamaServer(8080, "m.gguf");

        Assert.DoesNotContain("ctx-size", spec.Arguments);
        Assert.DoesNotContain("gpu-layers", spec.Arguments);
    }

    [Fact]
    public void ActionGrammar_ExistsAndConstrainsThinFields()
    {
        string grammar = File.ReadAllText(FindRepoFile("models/action.gbnf"));

        Assert.Contains("schema_version", grammar);
        Assert.Contains("anchor_text", grammar);
        Assert.Contains("confidence", grammar);
        Assert.Contains("Low", grammar);
        Assert.Contains("High", grammar);
        Assert.DoesNotContain("pct", grammar);
        Assert.DoesNotContain("coords", grammar);
        Assert.DoesNotContain("next", grammar);
    }

    private static string FindRepoFile(string relative)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"找不到 {relative}");
    }
}
