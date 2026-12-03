using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Pixel;

// 逐像素判区间，命中数除以ROI面积得当帧占比，ROI外的像素不参与
public sealed class HsvPixelSentinel : IPixelSentinel
{
    public string Id => "pixel_sentinel";

    public bool Available => true;

    public PixelHit Detect(RoiFrame frame, PixelSpec spec)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Bgra.IsEmpty)
        {
            return new PixelHit(spec.SignalId, 0, 0.0);
        }

        PixelRect roi = Clip(spec.Roi, frame.Width, frame.Height);
        if (roi.IsEmpty) { return new PixelHit(spec.SignalId, 0, 0.0); }

        // 采集层恒返回整帧，行间可能有padding，跨度不能按宽乘4算
        int stride = frame.Stride > 0 ? frame.Stride : frame.Width * 4;
        ReadOnlySpan<byte> pixels = frame.Bgra.Span;
        HsvRange range = spec.Range;
        int matches = 0;
        long sumX = 0;
        long sumY = 0;

        for (int y = roi.Y; y < roi.Y + roi.H; y++)
        {
            int row = y * stride;
            for (int x = roi.X; x < roi.X + roi.W; x++)
            {
                int at = row + x * 4;
                if (!InRange(pixels[at], pixels[at + 1], pixels[at + 2], range)) { continue; }
                matches++;
                sumX += x;
                sumY += y;
            }
        }

        double cx = matches > 0 ? (double)sumX / matches : 0;
        double cy = matches > 0 ? (double)sumY / matches : 0;
        return new PixelHit(spec.SignalId, matches, (double)matches / (roi.W * roi.H), cx, cy);
    }

    // 先比V再比S，两者整数就能算完，H要除法所以放最后
    private static bool InRange(byte b, byte g, byte r, HsvRange range)
    {
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        int delta = max - min;

        double v = max / 255.0;
        if (v < range.VMin || v > range.VMax) { return false; }

        double s = max == 0 ? 0.0 : (double)delta / max;
        if (s < range.SMin || s > range.SMax) { return false; }

        // 灰阶没有色相，S下限为0时才算命中
        if (delta == 0) { return range.HueOk(0); }

        double h;
        if (max == r)
        {
            h = (double)(g - b) / delta;
            if (h < 0) { h += 6; }
        }
        else if (max == g)
        {
            h = (double)(b - r) / delta + 2;
        }
        else
        {
            h = (double)(r - g) / delta + 4;
        }

        return range.HueOk(h / 6);
    }

    // 帧外部分直接丢掉，不补也不并
    private static PixelRect Clip(PixelRect roi, int width, int height)
    {
        int x0 = Math.Clamp(roi.X, 0, width);
        int y0 = Math.Clamp(roi.Y, 0, height);
        int x1 = Math.Clamp(roi.X + roi.W, x0, width);
        int y1 = Math.Clamp(roi.Y + roi.H, y0, height);
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }
}
