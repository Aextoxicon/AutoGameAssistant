using System.IO;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Tooling.Exec.Guide;

namespace AutoGameAssistant.Tooling.Exec.Llm;

public readonly record struct CandidateIr(string Kind, string Element, string RefRoi, string Status);

// 编译期把攻略整理成候选IR（元素/坐标/动作），模型只有提名权
public interface ILlm
{
    string Id { get; }
    IReadOnlyList<CandidateIr> Compile(IReadOnlyList<GuideHit> guides);
}

public sealed class StubLlm : ILlm
{
    public string Id => "text_llm";

    public IReadOnlyList<CandidateIr> Compile(IReadOnlyList<GuideHit> guides) => [];
}

public static class LocalLlmSpecs
{
    public const string ModelFile = "qwen3-0.6b-q4_k_m.gguf";
    public const string GrammarFile = "action.gbnf";

    public static ModelServerSpec Qwen06B(string modelDir, int port = 8080, string? exePath = null) =>
        ModelServerSpec.ForLlamaServer(
            port,
            Path.Combine(modelDir, ModelFile),
            grammar: Path.Combine(modelDir, GrammarFile),
            exePath: LlamaServerLocator.Resolve(exePath),
            contextSize: 2048,
            gpuLayers: 0);
}
