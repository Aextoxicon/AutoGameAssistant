using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Tests;

// 只统计有彩度的像素，H按环形统计
public class ColorSamplerTests
{
    [Fact]
    public void Sample_FlatYellow_ProducesTightHueBand()
    {
        RoiFrame frame = Frame(40, 40, (_, _) => (B: (byte)0, G: (byte)210, R: (byte)255));

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, new PixelRect(0, 0, 40, 40));

        Assert.NotNull(sampled);
        Assert.Equal(1600, sampled!.Samples);
        // 纯黄的H约0.1373，上下各减加0.04容差
        Assert.InRange(sampled.HsvMin[0], 0.08, 0.11);
        Assert.InRange(sampled.HsvMax[0], 0.16, 0.19);
        Assert.True(sampled.HsvMin[1] > 0.9);
    }

    [Fact]
    public void Sample_RedCrossingZero_WrapsHueBand()
    {
        // 纯红H≈0，深红H≈0.98，直接算术平均会算出中间的绿色
        RoiFrame frame = Frame(40, 40, (x, _) =>
            x % 2 == 0 ? (B: (byte)0, G: (byte)0, R: (byte)255) : (B: (byte)30, G: (byte)0, R: (byte)255));

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, new PixelRect(0, 0, 40, 40));

        Assert.NotNull(sampled);
        Assert.True(sampled!.HsvMin[0] > sampled.HsvMax[0], "跨0时下界应大于上界");
        Assert.True(sampled.HsvMin[0] > 0.9 || sampled.HsvMax[0] < 0.1);
    }

    [Fact]
    public void Sample_AllBlack_ReturnsNull()
    {
        RoiFrame frame = Frame(20, 20, (_, _) => (B: (byte)0, G: (byte)0, R: (byte)0));

        Assert.Null(ColorSampler.Sample(frame, new PixelRect(0, 0, 20, 20)));
    }

    [Fact]
    public void Sample_GrayRegion_ReturnsNull()
    {
        RoiFrame frame = Frame(20, 20, (_, _) => (B: (byte)128, G: (byte)128, R: (byte)128));

        Assert.Null(ColorSampler.Sample(frame, new PixelRect(0, 0, 20, 20)));
    }

    [Fact]
    public void Sample_ClipsRectOutsideFrame()
    {
        RoiFrame frame = Frame(20, 20, (_, _) => (B: (byte)0, G: (byte)210, R: (byte)255));

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, new PixelRect(10, 10, 100, 100));

        Assert.NotNull(sampled);
        Assert.Equal(100, sampled!.Samples);
    }

    [Fact]
    public void Sample_FlatYellow_NotTooWide()
    {
        RoiFrame frame = Frame(40, 40, (_, _) => (B: (byte)0, G: (byte)210, R: (byte)255));

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, new PixelRect(0, 0, 40, 40));

        Assert.NotNull(sampled);
        Assert.False(sampled!.IsTooWide);
        Assert.True(sampled.SSpread < ColorSampler.MaxSaturationSpread);
        Assert.True(sampled.VSpread < ColorSampler.MaxValueSpread);
        Assert.True(sampled.HueInlierRatio > ColorSampler.MinHueInlierRatio);
    }

    [Fact]
    public void Sample_WideSaturation_TooWide()
    {
        // 左半纯红S=1，右半淡红S≈0.4，色相都在0附近，只有S跨度超线
        RoiFrame frame = Frame(40, 40, (x, _) =>
            x < 20 ? (B: (byte)0, G: (byte)0, R: (byte)255) : (B: (byte)153, G: (byte)153, R: (byte)255));

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, new PixelRect(0, 0, 40, 40));

        Assert.NotNull(sampled);
        Assert.True(sampled!.SSpread > ColorSampler.MaxSaturationSpread);
        Assert.True(sampled.IsTooWide);
    }

    [Fact]
    public void Sample_WideValue_TooWide()
    {
        // 红由暗到亮渐变，S恒为1、H恒为0，只有V跨度超线
        RoiFrame frame = Frame(40, 40, (x, _) =>
            (B: (byte)0, G: (byte)0, R: (byte)(90 + x * 4)));

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, new PixelRect(0, 0, 40, 40));

        Assert.NotNull(sampled);
        Assert.True(sampled!.VSpread > ColorSampler.MaxValueSpread);
        Assert.True(sampled.IsTooWide);
    }

    [Fact]
    public void Sample_MixedHues_TooWide()
    {
        // 纯红+纯蓝各半，圆形均值落在洋红，两端都不在区间内，H内点极低
        RoiFrame frame = Frame(40, 40, (x, _) =>
            x < 20 ? (B: (byte)0, G: (byte)0, R: (byte)255) : (B: (byte)255, G: (byte)0, R: (byte)0));

        ColorSampler.Sampled? sampled = ColorSampler.Sample(frame, new PixelRect(0, 0, 40, 40));

        Assert.NotNull(sampled);
        Assert.True(sampled!.HueInlierRatio < ColorSampler.MinHueInlierRatio);
        Assert.True(sampled.IsTooWide);
    }

    [Theory]
    [InlineData(0.8, 0.4)]
    [InlineData(0.02, 0.02)]
    [InlineData(0.0, 0.02)]
    public void SuggestMinRatio_HalvesWithFloor(double ratio, double expected)
    {
        Assert.Equal(expected, ColorSampler.SuggestMinRatio(ratio), 4);
    }

    [Fact]
    public void LoadBmp_RoundTripsSavedFrame()
    {
        RoiFrame frame = Frame(8, 6, (x, _) => (B: (byte)x, G: (byte)(x * 2), R: (byte)(x * 3)));
        string path = Path.Combine(Path.GetTempPath(), "aga-bmp-" + Guid.NewGuid().ToString("N") + ".bmp");

        try
        {
            FrameImage.SaveBmp(path, frame);
            RoiFrame loaded = FrameImage.LoadBmp(path);

            Assert.Equal(frame.Width, loaded.Width);
            Assert.Equal(frame.Height, loaded.Height);
            Assert.Equal(frame.Bgra.ToArray(), loaded.Bgra.ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static RoiFrame Frame(int width, int height, Func<int, int, (byte B, byte G, byte R)> color)
    {
        byte[] bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (byte b, byte g, byte r) = color(x, y);
                int at = (y * width + x) * 4;
                bgra[at] = b;
                bgra[at + 1] = g;
                bgra[at + 2] = r;
                bgra[at + 3] = 255;
            }
        }

        return new RoiFrame("t", 0, bgra, width, height, width * 4);
    }
}
