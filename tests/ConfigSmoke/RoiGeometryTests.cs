using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Tests;

public class RoiGeometryTests
{
    [Fact]
    public void FromPct_On1080p_MapsToPixels()
    {
        PixelRect rect = PixelRect.FromPct([0.3, 0.02, 0.4, 0.06], 1920, 1080);

        Assert.Equal(new PixelRect(576, 21, 768, 66), rect);
    }

    [Fact]
    public void FromPct_OverflowingBox_ClampsToFrame()
    {
        PixelRect rect = PixelRect.FromPct([0.9, 0.9, 0.5, 0.5], 100, 100);

        Assert.Equal(new PixelRect(90, 90, 10, 10), rect);
    }

    [Fact]
    public void FromPct_WithShortArray_ReturnsEmpty()
    {
        Assert.True(PixelRect.FromPct([0.1, 0.2], 1920, 1080).IsEmpty);
    }

    [Fact]
    public void FromPct_WithZeroFrame_ReturnsEmpty()
    {
        Assert.True(PixelRect.FromPct([0.1, 0.2, 0.3, 0.4], 0, 1080).IsEmpty);
    }

    [Fact]
    public void ToPct_RoundTripsThroughFromPct()
    {
        PixelRect rect = PixelRect.FromPct([0.3, 0.02, 0.4, 0.06], 1920, 1080);

        double[] pct = rect.ToPct(1920, 1080);

        // 往返精度受像素量化限制，容差取到像素级
        Assert.Equal(4, pct.Length);
        Assert.Equal(0.3, pct[0], 2);
        Assert.Equal(0.02, pct[1], 2);
        Assert.Equal(0.4, pct[2], 2);
        Assert.Equal(0.06, pct[3], 2);
    }

    [Fact]
    public void Whole_CoversFrame()
    {
        Assert.Equal(new PixelRect(0, 0, 1920, 1080), PixelRect.Whole(1920, 1080));
    }
}
