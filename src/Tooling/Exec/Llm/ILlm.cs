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
