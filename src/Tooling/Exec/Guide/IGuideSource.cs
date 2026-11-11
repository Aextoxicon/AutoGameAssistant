namespace AutoGameAssistant.Tooling.Exec.Guide;

public readonly record struct GuideHit(string Url, string Sha256, string Text);

// 攻略检索契约：编译期从本地/联网找游戏攻略，只提取文本不整理
public interface IGuideSource
{
    string Id { get; }
    IReadOnlyList<GuideHit> Search(string gameId, string query);
}

public sealed class StubGuideSource : IGuideSource
{
    public string Id => "guide_source";

    public IReadOnlyList<GuideHit> Search(string gameId, string query) => [];
}
