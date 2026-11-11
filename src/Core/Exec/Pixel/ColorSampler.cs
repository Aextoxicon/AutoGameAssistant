using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Pixel;

// 只统计有彩度的像素，暗灰背景不参与
public static class ColorSampler
{
    // 低于此饱和度/亮度的像素视为背景，取色阈值太松会把阴影一起算进来
    public const double MinSaturation = 0.25;
    public const double MinValue = 0.15;

    // H的容差固定一档，S/V按分位取，避免单个反光像素把上界顶到1
    public const double HueTolerance = 0.04;
    public const double LowPercentile = 0.05;
    public const double HighPercentile = 0.95;

    // 样本太少说明这块区域没有稳定颜色，返回null让调用方别生成哨兵
    public const int MinSamples = 16;

    // 跨度超线或色相太散，说明这块是渐变或混杂色，不适合当哨兵
    public const double MaxSaturationSpread = 0.30;
    public const double MaxValueSpread = 0.30;
    public const double MinHueInlierRatio = 0.70;

    public sealed record Sampled(
        double[] HsvMin,
        double[] HsvMax,
        double Ratio,
        int Samples,
        double SSpread,
        double VSpread,
        double HueInlierRatio)
    {
        public bool IsTooWide => SSpread > MaxSaturationSpread
            || VSpread > MaxValueSpread
            || HueInlierRatio < MinHueInlierRatio;
    }

    public static Sampled? Sample(RoiFrame frame, PixelRect rect)
    {
        PixelRect roi = Clip(rect, frame.Width, frame.Height);
        if (roi.IsEmpty) { return null; }

        int stride = frame.Stride > 0 ? frame.Stride : frame.Width * 4;
        ReadOnlySpan<byte> pixels = frame.Bgra.Span;

        List<double> hues = [];
        List<double> sats = [];
        List<double> vals = [];
        int total = roi.W * roi.H;

        for (int y = roi.Y; y < roi.Y + roi.H; y++)
        {
            int row = y * stride;
            for (int x = roi.X; x < roi.X + roi.W; x++)
            {
                int at = row + x * 4;
                (double h, double s, double v) = RgbToHsv(pixels[at + 2], pixels[at + 1], pixels[at]);
                if (s < MinSaturation || v < MinValue) { continue; }
                hues.Add(h);
                sats.Add(s);
                vals.Add(v);
            }
        }

        if (hues.Count < MinSamples) { return null; }

        double hCenter = CircularMean(hues);
        double hMin = Wrap(hCenter - HueTolerance);
        double hMax = Wrap(hCenter + HueTolerance);

        sats.Sort();
        vals.Sort();
        double sLow = Percentile(sats, LowPercentile);
        double sHigh = Percentile(sats, HighPercentile);
        double vLow = Percentile(vals, LowPercentile);
        double vHigh = Percentile(vals, HighPercentile);
        double sMin = Math.Max(0, sLow - 0.05);
        double sMax = Math.Min(1, sHigh + 0.05);
        double vMin = Math.Max(0, vLow - 0.05);
        double vMax = Math.Min(1, vHigh + 0.05);

        double ratio = (double)hues.Count / total;
        return new Sampled(
            [Round(hMin), Round(sMin), Round(vMin)],
            [Round(hMax), Round(sMax), Round(vMax)],
            Math.Round(ratio, 4),
            hues.Count,
            Round(sHigh - sLow),
            Round(vHigh - vLow),
            Round(HueInlierRatio(hues, hMin, hMax)));
    }

    // 建议下限取实际占比的一半，画面变化时留余量
    public static double SuggestMinRatio(double ratio) => Math.Round(Math.Max(0.02, ratio * 0.5), 4);

    private static double Wrap(double h)
    {
        double wrapped = h % 1.0;
        return wrapped < 0 ? wrapped + 1 : wrapped;
    }

    // 落在H区间内的有彩像素占比，太低说明色相太散，圆形均值算出的中心没有代表性
    private static double HueInlierRatio(List<double> hues, double hMin, double hMax)
    {
        bool wraps = hMin > hMax;
        int inliers = 0;
        foreach (double h in hues)
        {
            bool inside = wraps ? h >= hMin || h <= hMax : h >= hMin && h <= hMax;
            if (inside) { inliers++; }
        }

        return (double)inliers / hues.Count;
    }

    // H是环形量，直接求算术平均会在红跨0时算出中间值
    private static double CircularMean(List<double> hues)
    {
        double sin = 0;
        double cos = 0;
        foreach (double h in hues)
        {
            double angle = h * Math.PI * 2;
            sin += Math.Sin(angle);
            cos += Math.Cos(angle);
        }

        double mean = Math.Atan2(sin, cos) / (Math.PI * 2);
        return Wrap(mean);
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) { return 0; }
        double index = p * (sorted.Count - 1);
        int low = (int)Math.Floor(index);
        int high = Math.Min(sorted.Count - 1, low + 1);
        double weight = index - low;
        return sorted[low] * (1 - weight) + sorted[high] * weight;
    }

    private static double Round(double value) => Math.Round(value, 4);

    private static PixelRect Clip(PixelRect rect, int width, int height)
    {
        int x0 = Math.Max(0, rect.X);
        int y0 = Math.Max(0, rect.Y);
        int x1 = Math.Min(width, rect.X + rect.W);
        int y1 = Math.Min(height, rect.Y + rect.H);
        return x1 <= x0 || y1 <= y0 ? default : new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    // H以整圈为1，S/V取最大值归一
    private static (double H, double S, double V) RgbToHsv(byte r, byte g, byte b)
    {
        double rf = r / 255.0;
        double gf = g / 255.0;
        double bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;

        double v = max;
        double s = max <= 0 ? 0 : delta / max;
        if (delta <= 0) { return (0, s, v); }

        double h;
        if (max == rf) { h = ((gf - bf) / delta) % 6; }
        else if (max == gf) { h = (bf - rf) / delta + 2; }
        else { h = (rf - gf) / delta + 4; }

        h /= 6;
        return (Wrap(h), s, v);
    }
}
