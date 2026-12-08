using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core.Mcp;

internal sealed class WindowObservationService
{
    public const long CacheTtlMs = 750;

    // 最近一次观测失败的原因，观测成功即清空，供调用方诊断
    public static string? LastOcrError { get; private set; }

    private static readonly WindowObservationService Instance = new();
    private readonly object _gate = new();
    private readonly Dictionary<IntPtr, Entry> _entries = [];

    public static RoiFrame CaptureFrame(string title)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        return hwnd == IntPtr.Zero ? default : Instance.ReadFrame(hwnd);
    }

    public static ObserveOutcome? ObserveWindow(
        string title,
        string? lang,
        string? snapshotPath,
        GameConfig? config,
        bool forceRefresh)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(title);
        return hwnd == IntPtr.Zero ? null : Instance.Observe(hwnd, lang, snapshotPath, config, forceRefresh);
    }

    public static void Invalidate(IntPtr hwnd)
    {
        lock (Instance._gate)
        {
            if (Instance._entries.TryGetValue(hwnd, out Entry? entry)) { entry.Cache.Invalidate(); }
        }
    }

    private RoiFrame ReadFrame(IntPtr hwnd)
    {
        lock (_gate)
        {
            Entry? entry = GetEntry(hwnd);
            return entry is null ? default : ReadFrame(entry);
        }
    }

    private ObserveOutcome? Observe(
        IntPtr hwnd,
        string? lang,
        string? snapshotPath,
        GameConfig? config,
        bool forceRefresh)
    {
        lock (_gate)
        {
            Entry? entry = GetEntry(hwnd);
            if (entry is null) { return null; }
            RoiFrame frame = ReadFrame(entry);
            if (frame.Bgra.Length == 0) { return null; }

            FrameSignal signal = FrameSignals.Analyze(frame);
            if (!SimdOcrSource.SupportsLang(lang))
            {
                LastOcrError = $"Simd引擎仅支持中文，收到{lang}";
                return null;
            }
            string key = "simd|" + (lang ?? "");
            long now = Environment.TickCount64;
            if (!forceRefresh && entry.Cache.TryGet(signal.Digest, key, now, CacheTtlMs, out List<OcrLine>? cached))
            {
                LastOcrError = null;
                return BuildOutcome(frame, cached!, snapshotPath, signal, config);
            }

            IOcrSource ocr = new SimdOcrSource();
            if (!ocr.Available)
            {
                LastOcrError = $"OCR模型不可用: {SimdOcrSource.LoadError ?? "无失败记录"}";
                return null;
            }
            List<OcrLine> lines;
            try
            {
                lines = [.. ocr.Read(frame, new OcrReadSpec(lang, 0, 0, 0, 0))];
            }
            catch (Exception ex)
            {
                LastOcrError = $"OCR读取失败: {ex.Message}";
                return null;
            }
            LastOcrError = null;
            entry.Cache.Set(signal.Digest, key, now, lines);
            return BuildOutcome(frame, lines, snapshotPath, signal, config);
        }
    }

    private static ObserveOutcome BuildOutcome(
        RoiFrame frame,
        List<OcrLine> lines,
        string? snapshotPath,
        FrameSignal signal,
        GameConfig? config)
    {
        string? snapshot = null;
        string? snapshotError = null;
        if (!string.IsNullOrWhiteSpace(snapshotPath))
        {
            try
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(snapshotPath));
                if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); }
                FrameImage.SaveBmp(snapshotPath, frame);
                snapshot = snapshotPath;
            }
            catch (Exception ex)
            {
                snapshotError = ex.Message;
            }
        }

        PageRecognition? page = config is null || config.Pages.Count == 0
            ? null
            : PageMatcher.Match(lines, config.Pages, config.CoordinateTable, frame.Width, frame.Height);
        return new ObserveOutcome(
            frame.Width, frame.Height, lines, snapshot, snapshotError, signal, page, frame);
    }

    private Entry? GetEntry(IntPtr hwnd)
    {
        if (_entries.TryGetValue(hwnd, out Entry? existing) && existing.Capture.Available) { return existing; }
        if (existing is not null)
        {
            existing.Capture.Dispose();
            _entries.Remove(hwnd);
        }

        var capture = new WgcCaptureBackend(hwnd);
        if (!capture.Available) { capture.Dispose(); return null; }
        var entry = new Entry(capture);
        _entries.Add(hwnd, entry);
        return entry;
    }

    private static RoiFrame ReadFrame(Entry entry)
    {
        for (int i = 0; i < 50; i++)
        {
            RoiFrame frame = entry.Capture.ReadRoi("screen", i);
            if (frame.Bgra.Length > 0) { return frame; }
            Thread.Sleep(20);
        }
        return default;
    }

    private sealed class Entry(WgcCaptureBackend capture)
    {
        public WgcCaptureBackend Capture { get; } = capture;
        public ObservationCache<List<OcrLine>> Cache { get; } = new();
    }
}
