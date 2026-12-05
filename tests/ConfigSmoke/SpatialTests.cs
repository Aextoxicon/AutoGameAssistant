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

    // 朝上的小箭头，大三角头在上，小梯形尾在下，两块分离模拟游戏内图标
    private static void PaintArrow(byte[] buf)
    {
        for (int y = 100; y <= 118; y++)
        {
            int half = (y - 100) / 2;
            for (int x = 120 - half; x <= 120 + half; x++) { Set(buf, W, x, y, 255, 231, 149); }
        }
        int[] tail = [2, 3, 3, 2, 1, 0];
        for (int y = 121; y <= 126; y++)
        {
            int half = tail[y - 121];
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
            for (int y = 88; y <= 96; y++)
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

    // 更宽的箭头，大三角头在上，小梯形尾在下，两块分离
    private static void PaintWideArrow(byte[] buf)
    {
        for (int y = 100; y <= 118; y++)
        {
            int half = (y - 100) * 3 / 4;
            for (int x = 120 - half; x <= 120 + half; x++) { Set(buf, W, x, y, 255, 231, 149); }
        }
        int[] tail = [3, 4, 4, 3, 2, 1];
        for (int y = 121; y <= 126; y++)
        {
            int half = tail[y - 121];
            for (int x = 120 - half; x <= 120 + half; x++) { Set(buf, W, x, y, 255, 231, 149); }
        }
    }

    [Fact]
    public void Measure_WideArrow_HeadingFromTailToHead()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintWideArrow(buf);
            PaintCyan(buf, 120, 60);
        });

        SpatialReading reading = MinimapSpatial.Measure(frame, new SpatialOptions())!;

        double headingOff = (reading.Heading + 180) % 360 - 180;
        Assert.True(Math.Abs(headingOff) <= 10, $"heading={reading.Heading}");
        Assert.InRange(reading.Err!.Value, -10, 10);
    }

    // 小地图左上角有青色UI条，旧算法全局平均会把目标方位拉偏
    [Fact]
    public void Measure_CyanUiBarDoesNotHijackTargetBearing()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrow(buf);
            for (int y = 36; y <= 50; y++)
            {
                for (int x = 30; x <= 75; x++) { Set(buf, W, x, y, 0, 230, 230); }
            }
            PaintCyan(buf, 200, 120);
        });

        SpatialReading reading = MinimapSpatial.Measure(frame, new SpatialOptions())!;

        Assert.InRange(reading.Err!.Value, 70, 110);
        Assert.Equal("turn", MinimapSpatial.Decide(reading, new SpatialOptions()));
    }

    // 朝deg方向画分离箭头，头在前尾在后
    private static void PaintArrowHeading(byte[] buf, double deg)
    {
        double rad = deg * Math.PI / 180;
        double ux = Math.Sin(rad), uy = -Math.Cos(rad);
        double vx = -uy, vy = ux;
        for (int t = -6; t <= 12; t++)
        {
            int half = (12 - t) / 2;
            for (int s = -half; s <= half; s++)
            {
                Set(buf, W, (int)Math.Round(120 + ux * t + vx * s), (int)Math.Round(120 + uy * t + vy * s), 255, 231, 149);
            }
        }
        int[] tailWidth = [2, 3, 3, 2, 1, 0];
        for (int k = 0; k < 6; k++)
        {
            int half = tailWidth[k];
            for (int s = -half; s <= half; s++)
            {
                Set(buf, W, (int)Math.Round(120 + ux * (-10 - k) + vx * s), (int)Math.Round(120 + uy * (-10 - k) + vy * s), 255, 231, 149);
            }
        }
    }

    [Fact]
    public void Measure_ArrowRotated_HeadingFollowsTailToHead()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrowHeading(buf, 90);
            PaintCyan(buf, 120, 60);
        });

        SpatialReading reading = MinimapSpatial.Measure(frame, new SpatialOptions())!;
        Assert.InRange(reading.Heading, 82, 98);
    }

    [Fact]
    public void TurnDx_UsesMeasuredGain()
    {
        Assert.Equal(300, MinimapSpatial.TurnDx(30, 0.10));
        Assert.Equal(-90, MinimapSpatial.TurnDx(-9, 0.10));
        Assert.Equal(2000, MinimapSpatial.TurnDx(900, 0.10));
    }
}
