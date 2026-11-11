using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 每tick只取帧元信息，OCR/哨兵在native读帧仓
// 与ElementFrameSource共用ReadRois/ReadSentinels的ROI换算和元素编译
// 失败截图走capture.ReadRoi按需取帧
public sealed class NativeSessionFrameSource : IFrameSource
{
    private readonly GameConfig _config;
    private readonly WgcCaptureBackend _capture;
    private readonly IOcrSource _ocr;
    private readonly IPixelSentinel _pixel;
    private readonly ObservationCompiler _compiler;
    private readonly string? _lang;

    public ObservationFrame? LastFrame { get; private set; }

    public NativeSessionFrameSource(
        GameConfig config, WgcCaptureBackend capture, IOcrSource ocr, IPixelSentinel pixel,
        int width, int height, string? lang = null)
    {
        _config = config;
        _capture = capture;
        _ocr = ocr;
        _pixel = pixel;
        _compiler = new ObservationCompiler(config, width, height);
        _lang = lang;
    }

    public IReadOnlyList<Observation> Next(long tick)
    {
        LastFrame = null;
        if (!_capture.TryGetMeta(out int width, out int height, out int stride, out _)
            || width <= 0 || height <= 0)
        {
            return
            [
                new Observation(HealthGate.CaptureSignal, "0", State.Fail),
                new Observation(HealthGate.OcrSignal, "0", State.Warn)
            ];
        }

        // 引擎没起来时元素表只会全Absent，与画面真没东西同形
        if (!_ocr.Available)
        {
            return
            [
                new Observation(HealthGate.CaptureSignal, "1", State.Success),
                new Observation(HealthGate.OcrSignal, "0", State.Fail)
            ];
        }

        // 像素留在native，这里只给ROI换算用的宽高
        RoiFrame meta = new("screen", tick, ReadOnlyMemory<byte>.Empty, width, height, stride);
        IReadOnlyList<OcrLine> lines = ElementFrameSource.ReadRois(_ocr, meta, _config, _lang);
        IReadOnlyList<PixelHit> hits = ElementFrameSource.ReadSentinels(_pixel, meta, _config);
        ObservationFrame observed = _compiler.Compile(new ObservationEvidence(
            lines, hits, new HashSet<string>(StringComparer.Ordinal) { HealthGate.CaptureSignal }));
        LastFrame = observed;

        List<Observation> observations = ElementObservations.From(observed);
        ElementObservations.AppendSentinels(observations, hits);
        return observations;
    }
}
