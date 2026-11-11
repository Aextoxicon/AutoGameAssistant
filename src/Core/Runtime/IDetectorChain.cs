using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Embedding;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 帧到观测的翻译层，四类探测器共用一帧，接真实现只换构造参数
public interface IDetectorChain
{
    IReadOnlyList<Observation> Probe(long tick);
}

// 不产观测的空链，证据源本身就是探测器时用它，免得桩再往向量里塞四条假Warn
public sealed class NullDetectorChain : IDetectorChain
{
    public static NullDetectorChain Instance { get; } = new();

    public IReadOnlyList<Observation> Probe(long tick) => [];
}

// 默认构造四类探测器全为桩，真实实现需显式注入，未就绪的探测器产出Warn观测，不触发Fail硬停
public sealed class DetectorChain : IDetectorChain
{
    private readonly ICaptureBackend _capture;
    private readonly IOcrSource _ocr;
    private readonly IPixelSentinel _pixel;
    private readonly IEmbeddingIndex _embedding;

    public DetectorChain(
        ICaptureBackend? capture = null,
        IOcrSource? ocr = null,
        IPixelSentinel? pixel = null,
        IEmbeddingIndex? embedding = null)
    {
        _capture = capture ?? new StubCaptureBackend();
        _ocr = ocr ?? new FakeOcrSource();
        _pixel = pixel ?? new StubPixelSentinel();
        _embedding = embedding ?? new StubEmbeddingIndex();
    }

    public IReadOnlyList<Observation> Probe(long tick)
    {
        // 桩参数写死c3与红光，真实ROI与阈值应取自坐标表
        RoiFrame frame = _capture.ReadRoi("c3", tick);
        IReadOnlyList<OcrLine> lines = _ocr.Read(frame, OcrReadSpec.Whole);
        PixelSpec spec = new(
            "red_light", PixelRect.Whole(frame.Width, frame.Height),
            new HsvRange(0.95, 0.05, 0.6, 1.0, 0.6, 1.0));
        PixelHit hit = _pixel.Detect(frame, spec);
        NearestMatch? match = _embedding.Match(frame);

        return
        [
            new Observation(_capture.Id, $"bytes={frame.Bgra.Length}", Ready(_capture.Available)),
            new Observation(_ocr.Id, $"lines={lines.Count}", Ready(_ocr.Available)),
            new Observation(_pixel.Id, $"matches={hit.Matches}", Ready(_pixel.Available)),
            new Observation(_embedding.Id, match?.FixtureId ?? "no_match", Ready(_embedding.Available))
        ];
    }

    private static State Ready(bool available) => available ? State.Success : State.Warn;
}
