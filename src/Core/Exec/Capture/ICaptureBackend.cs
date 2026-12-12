namespace AutoGameAssistant.Core.Exec.Capture;

// 一帧ROI原始像素(BGRA)，捕获层产物，喂给OCR/像素/embedding三类探测器
public readonly record struct RoiFrame(
    string RoiId, long Tick, ReadOnlyMemory<byte> Bgra, int Width, int Height, int Stride,
    ulong NativeTs = 0, uint Gen = 0);

// 真实实现走WGC薄DLL取干净帧（见DependencyCatalog.wgc_capture）
public interface ICaptureBackend
{
    string Id { get; }
    bool Available { get; }
    RoiFrame ReadRoi(string roiId, long tick);
}

// 不产像素，Available=false，真实现见WgcCaptureBackend
public sealed class StubCaptureBackend : ICaptureBackend
{
    public string Id => "wgc_capture";
    public bool Available => false;

    public RoiFrame ReadRoi(string roiId, long tick) =>
        new(roiId, tick, ReadOnlyMemory<byte>.Empty, 0, 0, 0);
}
