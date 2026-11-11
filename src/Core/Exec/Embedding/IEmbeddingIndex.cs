using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Embedding;

// 近邻匹配结果：命中fixtureID+距离（越小越近）
public readonly record struct NearestMatch(string FixtureId, double Distance);

// embedding契约锚点：离线建索引，运行期只算近邻距离（见DependencyCatalog.embedding_index）
public interface IEmbeddingIndex
{
    string Id { get; }
    bool Available { get; }
    NearestMatch? Match(RoiFrame frame);
}

// 测试桩：永远null，真实离线索引未接，Available=false
public sealed class StubEmbeddingIndex : IEmbeddingIndex
{
    public string Id => "embedding_index";
    public bool Available => false;

    public NearestMatch? Match(RoiFrame frame) => null;
}
