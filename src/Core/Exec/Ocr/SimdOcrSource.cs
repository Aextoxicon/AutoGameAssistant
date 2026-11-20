using AutoGameAssistant.Core.Exec.Capture;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;

namespace AutoGameAssistant.Core.Exec.Ocr;

public sealed class SimdOcrSource : IOcrSource
{
    private static readonly Lazy<PaddleOcrAll> Shared = new(() =>
        PaddleOcrAll.LoadAsync(ChineseV6TinyModels.Default).GetAwaiter().GetResult());
    private static readonly object Gate = new();

    public string Id => "simd_paddleocr";

    public bool Available
    {
        get
        {
            try { _ = Shared.Value; return true; }
            catch { return false; }
        }
    }

    public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec)
    {
        if (frame.Bgra.IsEmpty || frame.Width <= 0 || frame.Height <= 0 || !Available) { return []; }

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
            result = Shared.Value.Run(pixels, width, height, stride, ImagePixelFormat.Bgra32);
        }

        List<OcrLine> lines = new(result.Lines.Length);
        foreach (PaddleOcrLine line in result.Lines)
        {
            PaddleOcrDetectionBox box = line.Box;
            float x = Math.Min(Math.Min(box.X1, box.X2), Math.Min(box.X3, box.X4)) + offsetX;
            float y = Math.Min(Math.Min(box.Y1, box.Y2), Math.Min(box.Y3, box.Y4)) + offsetY;
            float right = Math.Max(Math.Max(box.X1, box.X2), Math.Max(box.X3, box.X4)) + offsetX;
            float bottom = Math.Max(Math.Max(box.Y1, box.Y2), Math.Max(box.Y3, box.Y4)) + offsetY;
            lines.Add(new OcrLine(
                frame.RoiId,
                line.Text,
                line.RecognitionScore,
                new OcrBox(line.Text, x, y, right - x, bottom - y)));
        }
        return lines;
    }

    private static byte[] Crop(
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
