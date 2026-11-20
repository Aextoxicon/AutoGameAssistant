using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Tests;

public class FrameSignalTests
{
    [Fact]
    public void Analyze_PureColorHasLowDiversity()
    {
        FrameSignal signal = FrameSignals.Analyze(Solid(40, 40, 0, 0, 0));
        Assert.Equal(1, signal.DistinctColors);
        Assert.True(signal.Diversity < FrameSignals.PlainThreshold);
        Assert.Equal("plain", FrameSignals.Classify(0, signal));
    }

    [Fact]
    public void Analyze_VariedPixelsHaveHighDiversity()
    {
        FrameSignal signal = FrameSignals.Analyze(Checker(40, 40));
        Assert.True(signal.DistinctColors > 8);
        Assert.True(signal.Diversity > FrameSignals.PlainThreshold);
        Assert.Equal("textured", FrameSignals.Classify(0, signal));
    }

    [Fact]
    public void Classify_LinesAlwaysWin()
    {
        FrameSignal plain = FrameSignals.Analyze(Solid(40, 40, 0, 0, 0));
        Assert.Equal("text", FrameSignals.Classify(1, plain));
    }

    [Fact]
    public void Digest_IsStableForSameFrame()
    {
        RoiFrame frame = Checker(32, 32);
        Assert.Equal(FrameSignals.Analyze(frame).Digest, FrameSignals.Analyze(frame).Digest);
    }

    [Fact]
    public void Digest_ChangesWhenPixelChanges()
    {
        FrameSignal a = FrameSignals.Analyze(Solid(32, 32, 0, 0, 0));
        FrameSignal b = FrameSignals.Analyze(Solid(32, 32, 1, 0, 0));
        Assert.NotEqual(a.Digest, b.Digest);
    }

    [Fact]
    public void Analyze_FullResolutionSceneIsNotPlain()
    {
        FrameSignal signal = FrameSignals.Analyze(FullScene(1152, 648));
        Assert.Equal(1024, signal.DistinctColors);
        Assert.True(signal.Diversity > FrameSignals.PlainThreshold);
        Assert.Equal("textured", FrameSignals.Classify(0, signal));
    }

    [Fact]
    public void Analyze_FullResolutionSolidIsPlain()
    {
        FrameSignal signal = FrameSignals.Analyze(Solid(1152, 648, 0, 0, 0));
        Assert.Equal(1, signal.DistinctColors);
        Assert.True(signal.Diversity < FrameSignals.PlainThreshold);
        Assert.Equal("plain", FrameSignals.Classify(0, signal));
    }

    [Fact]
    public void Analyze_EmptyFrameReturnsZero()
    {
        RoiFrame empty = new("screen", 0, ReadOnlyMemory<byte>.Empty, 0, 0, 0);
        FrameSignal signal = FrameSignals.Analyze(empty);
        Assert.Equal("", signal.Digest);
        Assert.Equal(0, signal.DistinctColors);
        Assert.Equal(0, signal.Diversity);
    }

    private static RoiFrame Solid(int w, int h, byte r, byte g, byte b)
    {
        byte[] bytes = new byte[w * h * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = b;
            bytes[i + 1] = g;
            bytes[i + 2] = r;
            bytes[i + 3] = 255;
        }

        return new RoiFrame("screen", 0, bytes, w, h, w * 4);
    }

    // 全屏帧按采样序号铺1024种量化色，颜色规模对齐真实场景
    private static RoiFrame FullScene(int w, int h)
    {
        byte[] bytes = new byte[w * h * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            int idx = (i / FrameSignals.SampleStep) % 1024;
            bytes[i] = (byte)(((idx >> 8) & 0x03) << 6);
            bytes[i + 1] = (byte)(((idx >> 4) & 0x0F) << 4);
            bytes[i + 2] = (byte)((idx & 0x0F) << 4);
            bytes[i + 3] = 255;
        }

        return new RoiFrame("screen", 0, bytes, w, h, w * 4);
    }

    // 每个像素按坐标取色，做出高多样性帧
    private static RoiFrame Checker(int w, int h)
    {
        byte[] bytes = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int at = (y * w + x) * 4;
                bytes[at] = (byte)(x * 17 % 256);
                bytes[at + 1] = (byte)(y * 23 % 256);
                bytes[at + 2] = (byte)((x + y) * 31 % 256);
                bytes[at + 3] = 255;
            }
        }

        return new RoiFrame("screen", 0, bytes, w, h, w * 4);
    }
}
