using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Vision;
using AutoGameAssistant.Core.Mcp;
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

    // 自定义障碍带:水=蓝，射线命中后应报带名并绕行
    private static SpatialOptions WaterOptions(bool blocked)
    {
        var options = new SpatialOptions();
        return options with
        {
            GroundBands =
            [
                new GroundBand("water", new HsvBand(105, 135, 120, 255, 80, 255), blocked)
            ]
        };
    }

    [Fact]
    public void Measure_CustomBlockedBand_TurnsToOpen()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrow(buf);
            PaintCyan(buf, 120, 60);
            // 蓝色水带，HSV约H=105S=255V=255
            for (int y = 88; y <= 96; y++)
            {
                for (int x = 80; x <= 160; x++) { Set(buf, W, x, y, 0, 0, 255); }
            }
        });

        SpatialOptions options = WaterOptions(blocked: true);
        SpatialReading reading = MinimapSpatial.Measure(frame, options)!;

        Assert.Equal("water", reading.BlockedBy);
        Assert.True(reading.ClearancePx < 25, $"blocked={reading.BlockedBy} clearance={reading.ClearancePx} heading={reading.Heading}");
        Assert.Equal("turn_to_open", MinimapSpatial.Decide(reading, options));
    }

    [Fact]
    public void Measure_NonBlockedBand_StillWalks()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrow(buf);
            PaintCyan(buf, 120, 60);
            for (int y = 88; y <= 96; y++)
            {
                for (int x = 80; x <= 160; x++) { Set(buf, W, x, y, 0, 0, 255); }
            }
        });

        SpatialOptions options = WaterOptions(blocked: false);
        SpatialReading reading = MinimapSpatial.Measure(frame, options)!;

        Assert.Equal("water", reading.BlockedBy);
        Assert.Equal("walk", MinimapSpatial.Decide(reading, options));
    }

    [Theory]
    [InlineData(50, 50, "turn_left")]
    [InlineData(50, 120, "turn_left")]
    [InlineData(50, 190, "turn_left")]
    [InlineData(120, 50, "ahead")]
    [InlineData(120, 120, "ahead")]
    [InlineData(120, 190, "uturn")]
    [InlineData(190, 50, "turn_right")]
    [InlineData(190, 120, "turn_right")]
    [InlineData(190, 190, "turn_right")]
    public void GridTurn_MapsNineCells(int x, int y, string expected)
    {
        Assert.Equal(expected, MinimapSpatial.GridTurn(x, y, 30, 30, 250, 250));
    }

    [Fact]
    public void MeasureMarker_TemplateMatchLocatesTarget()
    {
        const int cx = 128, cy = 120, r = 10, tw = 24, th = 24;
        byte[] template = new byte[tw * th];
        for (int ty = 0; ty < th; ty++)
        {
            for (int tx = 0; tx < tw; tx++)
            {
                double d = Math.Sqrt((tx - tw / 2.0) * (tx - tw / 2.0) + (ty - th / 2.0) * (ty - th / 2.0));
                template[ty * tw + tx] = d >= r - 1 && d <= r + 1 ? (byte)240 : (byte)40;
            }
        }

        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 40, 40, 40);
            for (int ty = 0; ty < th; ty++)
            {
                for (int tx = 0; tx < tw; tx++)
                {
                    int x = cx - tw / 2 + tx, y = cy - th / 2 + ty;
                    byte v = template[ty * tw + tx];
                    Set(buf, W, x, y, v, v, v);
                }
            }
        });

        var options = new SpatialOptions(MarkerX0: 50, MarkerY0: 50, MarkerX1: 220, MarkerY1: 220)
        {
            MarkerTemplate = template,
            MarkerTemplateW = tw,
            MarkerTemplateH = th,
            MarkerMinScore = 0.5,
            UseMarker = true
        };
        SpatialReading reading = MinimapSpatial.MeasureMarker(frame, options)!;

        Assert.NotNull(reading);
        Assert.Equal("marker", reading.BlockedBy);
        Assert.InRange(reading.TargetX!.Value, cx - 3, cx + 3);
        Assert.InRange(reading.TargetY!.Value, cy - 3, cy + 3);
    }

    [Fact]
    public void MeasureGrid_NoArrow_StillFindsCyanTarget()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintCyan(buf, 190, 60);
        });

        Assert.Null(MinimapSpatial.Measure(frame, new SpatialOptions()));
        SpatialReading reading = MinimapSpatial.MeasureGrid(frame, new SpatialOptions())!;

        Assert.NotNull(reading);
        Assert.Null(reading.Bearing);
        Assert.Equal(190, reading.TargetX!.Value, precision: 0);
        Assert.Equal("turn_right", MinimapSpatial.GridTurn(
            reading.TargetX ?? 0, reading.TargetY ?? 0, 30, 30, 250, 250));
    }

    [Fact]
    public void FindTargetRing_LocksLargestCompactRing()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 40, 40, 50);
            // 目标圈：浅青高饱和亮环，画成连通圆环
            for (int y = 58; y <= 82; y++)
            {
                for (int x = 78; x <= 102; x++)
            {
                int dx = x - 90, dy = y - 70;
                int d2 = dx * dx + dy * dy;
                if (d2 >= 49 && d2 <= 121) { Set(buf, w, x, y, 132, 247, 255); }
            }
            }
            // 远处小噪点，面积更小不应被选
            for (int y = 200; y <= 203; y++)
            {
                for (int x = 220; x <= 223; x++) { Set(buf, w, x, y, 132, 247, 255); }
            }
        });

        var band = new HsvBand(88, 98, 50, 160, 200, 255);
        var ring = MinimapSpatial.FindTargetRing(frame, band, 0, 0, W, H);
        Assert.NotNull(ring);
        Assert.Equal(90, ring.Value.cx, precision: 3);
        Assert.Equal(70, ring.Value.cy, precision: 3);
    }

    private static readonly HsvBand HsvGuideBand = new(10, 30, 90, 255, 120, 255);

    private static void PaintGuide(byte[] buf, int x0, int y0, int x1, int y1)
    {
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                Set(buf, W, x, y, 255, 217, 64);
            }
        }
    }

    [Fact]
    public void FindGuideAnchor_PicksFarthestCluster()
    {
        var frame = MakeFrame((buf, w) =>
        {
            PaintGuide(buf, 40, 30, 60, 50);
            PaintGuide(buf, 180, 40, 200, 60);
            Set(buf, w, 50, 200, 40, 40, 40);
        });
        var anchor = MinimapSpatial.FindGuideAnchor(frame, HsvGuideBand, 0, 0, W, H, 50, 200);
        Assert.True(anchor.found);
        // 箭头在左下(50,200),右上簇(190,50)距离更远应被选中
        Assert.InRange(anchor.cx, 180, 200);
        Assert.InRange(anchor.cy, 40, 60);
    }

    [Fact]
    public void FindGuideAnchor_NoYellow_ReturnsNotFound()
    {
        var frame = MakeFrame((buf, w) => { });
        var anchor = MinimapSpatial.FindGuideAnchor(frame, HsvGuideBand, 0, 0, W, H, 120, 120);
        Assert.False(anchor.found);
    }

    [Fact]
    public void SteerErrDeg_RightSidePositive()
    {
        double err = MinimapSpatial.SteerErrDeg(190, 50, 120, 120);
        Assert.InRange(err, 1, 180);
    }

    [Fact]
    public void FindGuideAnchor_IgnoresClusterBehindArrow()
    {
        var frame = MakeFrame((buf, w) =>
        {
            PaintGuide(buf, 40, 40, 60, 60);
            PaintGuide(buf, 40, 210, 60, 230);
            Set(buf, w, 50, 120, 40, 40, 40);
        });
        var anchor = MinimapSpatial.FindGuideAnchor(frame, HsvGuideBand, 0, 0, W, H, 50, 120);
        Assert.True(anchor.found);
        Assert.InRange(anchor.cy, 40, 60);
    }

    [Fact]
    public void SteerErrSignedDeg_RightPositiveLeftNegative()
    {
        Assert.InRange(MinimapSpatial.SteerErrSignedDeg(190, 50, 120, 120), 44, 46);
        Assert.InRange(MinimapSpatial.SteerErrSignedDeg(50, 50, 120, 120), -46, -44);
    }

    [Fact]
    public void RouteSignal_OnlyLRA()
    {
        Assert.Equal("A", MinimapSpatial.RouteSignal(0, 10));
        Assert.Equal("A", MinimapSpatial.RouteSignal(-9.9, 10));
        Assert.Equal("R", MinimapSpatial.RouteSignal(10.1, 10));
        Assert.Equal("L", MinimapSpatial.RouteSignal(-10.1, 10));
    }

    [Fact]
    public void RouteSignalByCx_OnlyLRA()
    {
        Assert.Equal("L", MinimapSpatial.RouteSignalByCx(100, 1920, 640));
        Assert.Equal("A", MinimapSpatial.RouteSignalByCx(960, 1920, 640));
        Assert.Equal("R", MinimapSpatial.RouteSignalByCx(1800, 1920, 640));
    }

    [Fact]
    public void HeadingErrorDeg_SubtractsArrowHeading()
    {
        // 箭头朝上0度:目标在正上方偏差0,在右方偏差90度
        Assert.Equal(0, MinimapSpatial.HeadingErrorDeg(120, 50, 120, 120, 0), 1);
        Assert.Equal(90, MinimapSpatial.HeadingErrorDeg(190, 120, 120, 120, 0), 1);
        // 箭头朝右90度:目标在正上方偏差负90度,这是相对屏幕上方算法的关键区别
        Assert.Equal(-90, MinimapSpatial.HeadingErrorDeg(120, 50, 120, 120, 90), 1);
    }

    [Fact]
    public void FindArrow_ReturnsHeadToTailHeading()
    {
        RoiFrame frame = MakeFrame((buf, w) =>
        {
            Fill(buf, 110, 110, 110);
            PaintArrow(buf);
        });

        var arrow = MinimapSpatial.FindArrow(frame, new SpatialOptions());
        Assert.NotNull(arrow);
        Assert.InRange(arrow.Value.heading, -3.0, 3.0);
        Assert.InRange(arrow.Value.ax, 115, 125);
    }

    [Fact]
    public void FindArrowByTemplates_PicksBestDirection()
    {
        const int side = 24;
        byte[] MakeTemplate(double deg)
        {
            byte[] t = new byte[side * side];
            Array.Fill(t, (byte)40);
            int cx = side / 2;
            double a = deg * Math.PI / 180.0;
            for (int d = 2; d <= 8; d++)
            {
                for (int k = -d / 2; k <= d / 2; k++)
                {
                    double rx = k * Math.Cos(a) - (-d) * Math.Sin(a);
                    double ry = k * Math.Sin(a) + (-d) * Math.Cos(a);
                    int px = cx + (int)Math.Round(rx), py = cx + (int)Math.Round(ry);
                    if (px >= 0 && px < side && py >= 0 && py < side) { t[py * side + px] = 240; }
                }
            }
            return t;
        }
        var templates = new List<(byte[], double)>();
        foreach (double deg in new[] { 0.0, 90.0, 180.0, 270.0 }) { templates.Add((MakeTemplate(deg), deg)); }

        byte[] buf = new byte[W * H * 4];
        Fill(buf, 30, 30, 30);
        for (int d = 2; d <= 8; d++)
        {
            for (int k = -d / 2; k <= d / 2; k++) { Set(buf, W, 130 + k, 130 - d, 240, 240, 240); }
        }
        var frame = new RoiFrame("t", 0, buf, W, H, W * 4);
        var opts = new SpatialOptions(X0: 100, Y0: 100, X1: 160, Y1: 160)
        {
            ArrowTemplates = templates,
            ArrowTemplateMinScore = 0.5
        };

        var hit = MinimapSpatial.FindArrowByTemplates(frame, opts);
        Assert.NotNull(hit);
        Assert.Equal(0, hit.Value.heading, 1);
    }

}

// 转向自检:转向拍视角无响应连击到阈值判死，有响应或walk拍重置
public class DeadTurnGuardTests
{
    [Fact]
    public void NoResponseTicks_AccumulateToLimit()
    {
        int n = 0;
        for (int i = 0; i < PageActionExecutor.DeadTurnLimit; i++)
        {
            n = PageActionExecutor.DeadTurnNext(n, 300, 0, 0);
        }
        Assert.Equal(PageActionExecutor.DeadTurnLimit, n);
    }

    [Fact]
    public void HeadingResponded_Resets()
    {
        int n = PageActionExecutor.DeadTurnNext(0, 300, 0, 45);
        Assert.Equal(0, n);
    }

    [Fact]
    public void SmallDxOrFirstTurn_Ignored()
    {
        Assert.Equal(0, PageActionExecutor.DeadTurnNext(2, 10, 0, 0));
        Assert.Equal(0, PageActionExecutor.DeadTurnNext(2, 0, 0, 0));
    }

    [Fact]
    public void SubThresholdJitter_DoesNotCount()
    {
        // 0.3°抖动在阈值内也算无响应
        int n = PageActionExecutor.DeadTurnNext(0, 300, 0, 0.3);
        Assert.Equal(1, n);
        // 0.6°抖动算响应
        n = PageActionExecutor.DeadTurnNext(0, 300, 0, 0.6);
        Assert.Equal(0, n);
    }
}
