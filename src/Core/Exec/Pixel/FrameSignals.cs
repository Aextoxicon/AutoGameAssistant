using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Pixel;

// lines为空时用于区分splash与无文字界面
public sealed record FrameSignal(
    string Digest,
    int DistinctColors,
    double Diversity);

public static class FrameSignals
{
    // 全帧8MB无需逐字节遍历
    public const int SampleStep = 64;
    // RGB各取高4位进4096桶，抗压缩噪声
    private const int ColorShift = 4;
    // 多样性低于此值判纯色，疑似加载页
    public const double PlainThreshold = 0.10;
    // 归一化采样数封顶，避免全屏帧颜色被采样总数稀释
    public const int SampleCap = 4096;

    public static FrameSignal Analyze(RoiFrame frame)
    {
        ReadOnlySpan<byte> pixels = frame.Bgra.Span;
        if (pixels.Length == 0) { return new FrameSignal("", 0, 0); }

        uint hash = 2166136261;
        HashSet<int> colors = [];
        int samples = 0;
        // FNV-1a按RGBA顺序滚动，同一帧重复算必得同一值
        unchecked
        {
            for (int i = 0; i + 3 < pixels.Length; i += SampleStep)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                hash = (hash ^ b) * 16777619;
                hash = (hash ^ g) * 16777619;
                hash = (hash ^ r) * 16777619;
                hash = (hash ^ pixels[i + 3]) * 16777619;
                colors.Add(((r >> ColorShift) << 8) | ((g >> ColorShift) << 4) | (b >> ColorShift));
                samples++;
            }
        }

        double diversity = samples == 0 ? 0 : (double)colors.Count / Math.Min(samples, SampleCap);
        return new FrameSignal(hash.ToString("x8"), colors.Count, Math.Round(diversity, 4));
    }

    public static string Classify(int lineCount, FrameSignal signal)
    {
        if (lineCount > 0) { return "text"; }
        return signal.Diversity < PlainThreshold ? "plain" : "textured";
    }
}
