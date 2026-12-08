using AutoGameAssistant.Core.Exec.Capture;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;

namespace AutoGameAssistant.Core.Exec.Ocr;

public sealed class SimdOcrSource : IOcrSource
{
    private static readonly Lazy<PaddleOcrAll?> Shared = new(TryLoad);
    private static readonly object Gate = new();

    // 模型加载失败原因，Available为false时读这个诊断
    public static string? LoadError { get; private set; }

    private static PaddleOcrAll? TryLoad()
    {
        try { return PaddleOcrAll.LoadAsync(ChineseV6TinyModels.Default).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            LoadError = ex.Message;
            return null;
        }
    }

    public string Id => "simd_paddleocr";

    // Simd引擎只带中文模型，非中文语言直接拒绝，不静默返回空
    public static bool SupportsLang(string? lang) =>
        string.IsNullOrWhiteSpace(lang) ||
        lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public bool Available => Shared.Value is not null;

    public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec)
    {
        if (!SupportsLang(spec.Lang))
        {
            throw new ArgumentException($"Simd引擎仅支持中文，收到{spec.Lang}", nameof(spec));
        }

        PaddleOcrAll? engine = Shared.Value;
        if (frame.Bgra.IsEmpty || frame.Width <= 0 || frame.Height <= 0 || engine is null) { return []; }

        byte[]? crop = null;
        ReadOnlySpan<byte> pixels = frame.Bgra.Span;
        int width = frame.Width;
        int height = frame.Height;
        int stride = frame.Stride;
        int offsetX = 0;
        int offsetY = 0;
        if (spec.HasRoi)
        {
            crop = Crop(frame, spec, out width, out height, out offsetX, out offsetY);
            pixels = crop;
            stride = width * 4;
        }

        PaddleOcrResult result;
        lock (Gate)
        {
            result = engine.Run(pixels, width, height, stride, ImagePixelFormat.Bgra32);
        }

        List<OcrLine> lines = new(result.Lines.Length);
        foreach (PaddleOcrLine line in result.Lines)
        {
            PaddleOcrDetectionBox box = line.Box;
            float minX = Math.Min(Math.Min(box.X1, box.X2), Math.Min(box.X3, box.X4));
            float minY = Math.Min(Math.Min(box.Y1, box.Y2), Math.Min(box.Y3, box.Y4));
            float maxX = Math.Max(Math.Max(box.X1, box.X2), Math.Max(box.X3, box.X4));
            float maxY = Math.Max(Math.Max(box.Y1, box.Y2), Math.Max(box.Y3, box.Y4));
            (float boxX, float boxY, float boxW, float boxH) = OffsetBox(minX, minY, maxX, maxY, offsetX, offsetY);
            lines.Add(new OcrLine(
                frame.RoiId,
                line.Text,
                line.RecognitionScore,
                new OcrBox(line.Text, boxX, boxY, boxW, boxH)));
        }
        return lines;
    }

    // 包围盒从裁剪图坐标平移回整帧坐标，尺寸不变
    internal static (float X, float Y, float Width, float Height) OffsetBox(
        float minX, float minY, float maxX, float maxY, int offsetX, int offsetY) =>
        (minX + offsetX, minY + offsetY, maxX - minX, maxY - minY);

    internal static byte[] Crop(
        RoiFrame frame, OcrReadSpec spec, out int width, out int height, out int offsetX, out int offsetY)
    {
        offsetX = Math.Clamp(spec.X, 0, frame.Width - 1);
        offsetY = Math.Clamp(spec.Y, 0, frame.Height - 1);
        width = Math.Min(spec.W, frame.Width - offsetX);
        height = Math.Min(spec.H, frame.Height - offsetY);
        byte[] crop = new byte[width * height * 4];
        ReadOnlySpan<byte> src = frame.Bgra.Span;
        for (int y = 0; y < height; y++)
        {
            src.Slice((offsetY + y) * frame.Stride + offsetX * 4, width * 4)
                .CopyTo(crop.AsSpan(y * width * 4, width * 4));
        }
        return crop;
    }
}
