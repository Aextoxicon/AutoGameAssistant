using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Spatial;

namespace AutoGameAssistant.Tests;

public class SpatialTests
{
    private const int W = 260;
    private const int H = 240;

    private static RoiFrame MakeFrame(Action<byte[], int> paint)
    {
        byte[] buffer = new byte[W * H * 4];
        paint(buffer, W);
        return new RoiFrame("test", 0, buffer, W, H, W * 4);
    }

    private static void Set(byte[] buf, int w, int x, int y, byte r, byte g, byte b)
    {
        int offset = (y * w + x) * 4;
        buf[offset + 0] = b;
        buf[offset + 1] = g;
        buf[offset + 2] = r;
        buf[offset + 3] = 255;
    }

    private static void Fill(byte[] buf, byte r, byte g, byte b)
    {
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++) { Set(buf, W, x, y, r, g, b); }
        }
    }

    // 朝上的奶油色三角，质心约(120,122)，尖端(120,104)，面积约168px
    private static void PaintArrow(byte[] buf)
    {
        for (int y = 104; y <= 132; y++)
        {
            int half = (y - 104) / 5;
            for (int x = 120 - half; x <= 120 + half; x++) { Set(buf, W, x, y, 255, 231, 149); }
        }
    }

    private static void PaintCyan(byte[] buf, int cx, int cy)
    {
        for (int y = cy - 3; y <= cy + 3; y++)
        {
            for (int x = cx - 3; x <= cx + 3; x++) { Set(buf, W, x, y, 0, 230, 230); }
        }
    }

    [Fact]
    public void Measure_WithoutArrow_ReturnsNull()
    {
        RoiFrame frame = MakeFrame((buf, w) => Fill(buf, 110, 110, 110));

        Assert.Null(MinimapSpatial.Measure(frame, new SpatialOptions()));
    }

    [Fact]
    public void Measure_TargetAhead_ErrNearZeroAndWalks()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrow(buf);
            PaintCyan(buf, 120, 80);
        });

        var options = new SpatialOptions();
        SpatialReading reading = MinimapSpatial.Measure(frame, options)!;

        double headingOff = (reading.Heading + 180) % 360 - 180;
        Assert.True(Math.Abs(headingOff) <= 5, $"heading={reading.Heading}");
        Assert.InRange(reading.Err!.Value, -5, 5);
        Assert.True(reading.AlongPx > 20);
        Assert.Equal("walk", MinimapSpatial.Decide(reading, options));
    }

    [Fact]
    public void Measure_TargetRight_TurnsClockwise()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrow(buf);
            PaintCyan(buf, 170, 118);
        });

        var options = new SpatialOptions();
        SpatialReading reading = MinimapSpatial.Measure(frame, options)!;

        Assert.InRange(reading.Err!.Value, 80, 100);
        Assert.Equal("turn", MinimapSpatial.Decide(reading, options));
        Assert.True(MinimapSpatial.TurnDx(reading.Err.Value, 0.10) > 700);
    }

    [Fact]
    public void Measure_BlockedByVegetation_TurnsToOpen()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrow(buf);
            PaintCyan(buf, 120, 60);
            for (int y = 96; y <= 104; y++)
            {
                for (int x = 80; x <= 160; x++) { Set(buf, W, x, y, 30, 120, 40); }
            }
        });

        var options = new SpatialOptions();
        SpatialReading reading = MinimapSpatial.Measure(frame, options)!;

        Assert.Equal("veg", reading.BlockedBy);
        Assert.True(reading.ClearancePx < 25);
        Assert.Equal("turn_to_open", MinimapSpatial.Decide(reading, options));
    }

    [Fact]
    public void TurnDx_UsesMeasuredGain()
    {
        Assert.Equal(300, MinimapSpatial.TurnDx(30, 0.10));
        Assert.Equal(-90, MinimapSpatial.TurnDx(-9, 0.10));
        Assert.Equal(2000, MinimapSpatial.TurnDx(900, 0.10));
    }
}
