using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 元素表到观测向量的唯一入口，决策层只认观测，元素身份靠id、区域归属靠RoiId
public static class ElementObservations
{
    // ocr_ok紧跟capture_ok，健康门按这两个位判传感器是不是病了
    public static List<Observation> From(ObservationFrame frame, bool ocrOk = true)
    {
        List<Observation> observations =
        [
            new Observation(HealthGate.CaptureSignal, "1", State.Success),
            new Observation(HealthGate.OcrSignal, ocrOk ? "1" : "0", ocrOk ? State.Success : State.Fail)
        ];

        foreach (ObservedElement element in frame.Elements)
        {
            observations.Add(new Observation(element.Id, element.Text, element.State, element.RoiId));
        }

        return observations;
    }

    // 哨兵另算一路信号，元素表只收语义元素，血条类没有配置元素时也得能判
    public static void AppendSentinels(List<Observation> observations, IReadOnlyList<PixelHit> hits)
    {
        foreach (PixelHit hit in hits)
        {
            State state = hit.Matches > 0 ? State.Success : State.Absent;
            observations.Add(new Observation(
                hit.SignalId, hit.Ratio.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture), state));
        }
    }
}

// 捕获→逐ROI做OCR+哨兵扫描→元素表→观测向量
// 与--observe共用同一条证据提取路径，避免两套“看到什么”的说法
public sealed class ElementFrameSource : IFrameSource
{
    private readonly GameConfig _config;
    private readonly ICaptureBackend _capture;
    private readonly IOcrSource _ocr;
    private readonly IPixelSentinel _pixel;
    private readonly ObservationCompiler _compiler;
    private readonly string? _lang;

    public ObservationFrame? LastFrame { get; private set; }

    // 指向捕获后端复用的缓冲区，只保证到下一次Next之前有效
    public RoiFrame? LastImage { get; private set; }

    public ElementFrameSource(
        GameConfig config, ICaptureBackend capture, IOcrSource ocr, IPixelSentinel pixel,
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
        RoiFrame frame = _capture.ReadRoi("screen", tick);
        LastFrame = null;
        LastImage = null;
        if (frame.Bgra.Length == 0)
        {
            return
            [
                new Observation(HealthGate.CaptureSignal, "0", State.Fail),
                // 没画面等于没跑OCR，引擎好坏不知道，报Warn不报Fail
                new Observation(HealthGate.OcrSignal, "0", State.Warn)
            ];
        }

        LastImage = frame;

        // 引擎没起来时元素表只会全Absent，与画面真的空同形，必须在这层断开
        if (!_ocr.Available)
        {
            return
            [
                new Observation(HealthGate.CaptureSignal, "1", State.Success),
                new Observation(HealthGate.OcrSignal, "0", State.Fail)
            ];
        }

        IReadOnlyList<OcrLine> lines = ReadRois(_ocr, frame, _config, _lang);
        IReadOnlyList<PixelHit> hits = ReadSentinels(_pixel, frame, _config);
        ObservationFrame observed = _compiler.Compile(new ObservationEvidence(
            lines, hits, new HashSet<string>(StringComparer.Ordinal) { HealthGate.CaptureSignal }));
        LastFrame = observed;

        List<Observation> observations = ElementObservations.From(observed);
        ElementObservations.AppendSentinels(observations, hits);
        return observations;
    }

    // 有ROI就逐块OCR，块越小耗时越低，没有ROI只能整帧
    public static IReadOnlyList<OcrLine> ReadRois(
        IOcrSource ocr, RoiFrame frame, GameConfig config, string? lang)
    {
        string? tag = lang ?? config.CoordinateTable.Ocr.Lang;
        IReadOnlyList<RoiDef> rois = config.CoordinateTable.Rois;
        if (rois.Count == 0)
        {
            return ocr.Read(frame, new OcrReadSpec(tag, 0, 0, 0, 0));
        }

        List<OcrLine> lines = [];
        foreach (RoiDef roi in rois)
        {
            if (roi.Pct.Length < 4) { continue; }

            PixelRect rect = PixelRect.FromPct(roi.Pct, frame.Width, frame.Height);
            if (rect.IsEmpty) { continue; }

            lines.AddRange(ocr.Read(
                frame with { RoiId = roi.Id },
                new OcrReadSpec(tag, rect.X, rect.Y, rect.W, rect.H)));
        }

        return lines;
    }

    // 哨兵按roi_ref换算成像素矩形，帧恒定整帧所以裁剪在这层做
    public static IReadOnlyList<PixelHit> ReadSentinels(
        IPixelSentinel pixel, RoiFrame frame, GameConfig config)
    {
        List<PixelHit> hits = [];
        foreach (SentinelDef sentinel in config.CoordinateTable.Sentinels)
        {
            RoiDef? roi = config.CoordinateTable.Rois
                .FirstOrDefault(x => x.Id.Equals(sentinel.RoiRef, StringComparison.Ordinal));
            if (roi is null || roi.Pct.Length < 4) { continue; }

            PixelRect rect = PixelRect.FromPct(roi.Pct, frame.Width, frame.Height);
            if (rect.IsEmpty) { continue; }

            HsvRange range = HsvRange.FromArrays(sentinel.HsvMin, sentinel.HsvMax);
            hits.Add(pixel.Detect(frame, new PixelSpec(sentinel.Id, rect, range)));
        }

        return hits;
    }
}
