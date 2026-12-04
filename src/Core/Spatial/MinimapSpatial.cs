using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Spatial;

// 小地图空间读数：朝向取箭头尖端，目标取青色点，ClearancePx为沿朝向射线撞到不可走像素的距离
public sealed record SpatialReading(
    double Heading,
    double? Bearing,
    double? Err,
    double AlongPx,
    double? LateralPx,
    int ClearancePx,
    string BlockedBy,
    double OpenDirDeg,
    int OpenClearancePx);

public sealed record SpatialOptions(
    int X0 = 55,
    int Y0 = 50,
    int X1 = 200,
    int Y1 = 205,
    double GainDegPerPx = 0.10,
    double TolDeg = 12.0,
    int MaxRayPx = 70,
    int ArrowMinPixels = 120,
    int ArrowMaxPixels = 400,
    int ArrowMaxBox = 32);

// 纯像素计算，不含IO；坐标沿用整帧像素，ROI由SpatialOptions给出
public static class MinimapSpatial
{
    public static SpatialReading? Measure(RoiFrame frame, SpatialOptions options)
    {
        if (frame.Bgra.Length == 0 || frame.Width <= 0 || frame.Height <= 0) { return null; }

        (int ax, int ay, double heading)? arrow = FindArrow(frame, options);
        if (arrow is null) { return null; }

        (int x, int y, double heading) = arrow.Value;
        double? bearing = null, err = null, lateral = null;
        double along = 0;

        if (TryCentroidCyan(frame, options, out double cx, out double cy))
        {
            bearing = DegOf(cx - x, cy - y);
            double sx = Math.Sin(heading * Math.PI / 180), sy = -Math.Cos(heading * Math.PI / 180);
            double vx = cx - x, vy = cy - y;
            along = vx * sx + vy * sy;
            lateral = vx * -sy + vy * sx;
            err = Wrap(bearing.Value - heading);
        }

        (int clearance, string blockedBy) = RayClearance(frame, options, x, y, heading);
        (double openDir, int openClear) = FindOpenDirection(frame, options, x, y, heading);

        return new SpatialReading(heading, bearing, err, along, lateral, clearance, blockedBy, openDir, openClear);
    }

    // 误差大先转；朝向被挡改朝最开阔方向；否则直走
    public static string Decide(SpatialReading reading, SpatialOptions options)
    {
        if (reading.Err is { } err && Math.Abs(err) > options.TolDeg) { return "turn"; }
        if (reading.Bearing is null) { return "turn_to_open"; }
        double need = reading.AlongPx > 0 ? Math.Max(8, reading.AlongPx * 0.6) : 8;
        if (reading.ClearancePx < need) { return "turn_to_open"; }
        return "walk";
    }

    public static int TurnDx(double errDeg, double gainDegPerPx)
    {
        double gain = gainDegPerPx == 0 ? 0.10 : gainDegPerPx;
        return (int)Math.Round(Math.Clamp(errDeg / gain, -2000, 2000));
    }

    private static (int ax, int ay, double heading)? FindArrow(RoiFrame frame, SpatialOptions o)
    {
        int w = frame.Width, h = frame.Height;
        int x0 = Math.Clamp(o.X0, 0, w - 1), x1 = Math.Clamp(o.X1, x0 + 1, w);
        int y0 = Math.Clamp(o.Y0, 0, h - 1), y1 = Math.Clamp(o.Y1, y0 + 1, h);

        var visited = new bool[(x1 - x0) * (y1 - y0)];
        var stack = new Stack<int>();
        (int count, double cx, double cy, int tipX, int tipY, double tipDist) best = default;
        double bestScore = -1;

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int idx = (y - y0) * (x1 - x0) + (x - x0);
                if (visited[idx] || !IsCream(frame, x, y)) { continue; }

                int count = 0;
                long sx = 0, sy = 0;
                int minX = x, maxX = x, minY = y, maxY = y;
                var pts = new List<(int X, int Y)>();
                visited[idx] = true;
                stack.Push(idx);

                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int cy2 = cur / (x1 - x0) + y0;
                    int cx2 = cur % (x1 - x0) + x0;
                    pts.Add((cx2, cy2));
                    count++;
                    sx += cx2;
                    sy += cy2;
                    if (cx2 < minX) { minX = cx2; }
                    if (cx2 > maxX) { maxX = cx2; }
                    if (cy2 < minY) { minY = cy2; }
                    if (cy2 > maxY) { maxY = cy2; }

                    foreach ((int dx, int dy) in Neighbors)
                    {
                        int nx = cx2 + dx, ny = cy2 + dy;
                        if (nx < x0 || nx >= x1 || ny < y0 || ny >= y1) { continue; }
                        int nidx = (ny - y0) * (x1 - x0) + (nx - x0);
                        if (visited[nidx] || !IsCream(frame, nx, ny)) { continue; }
                        visited[nidx] = true;
                        stack.Push(nidx);
                    }
                }

                if (count < o.ArrowMinPixels || count > o.ArrowMaxPixels) { continue; }
                if (maxX - minX + 1 > o.ArrowMaxBox || maxY - minY + 1 > o.ArrowMaxBox) { continue; }

                double gx = (double)sx / count, gy = (double)sy / count;
                (int tipX, int tipY, double tipDist) tip = (x, y, -1);
                foreach ((int px, int py) in pts)
                {
                    double d = (px - gx) * (px - gx) + (py - gy) * (py - gy);
                    if (d > tip.tipDist) { tip = (px, py, d); }
                }

                double score = count;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = (count, gx, gy, tip.tipX, tip.tipY, tip.tipDist);
                }
            }
        }

        if (bestScore < 0) { return null; }
        return ((int)Math.Round(best.cx), (int)Math.Round(best.cy), DegOf(best.tipX - best.cx, best.tipY - best.cy));
    }

    private static bool TryCentroidCyan(RoiFrame frame, SpatialOptions o, out double cx, out double cy)
    {
        int w = frame.Width, h = frame.Height;
        int x0 = Math.Clamp(o.X0, 0, w - 1), x1 = Math.Clamp(o.X1, x0 + 1, w);
        int y0 = Math.Clamp(o.Y0, 0, h - 1), y1 = Math.Clamp(o.Y1, y0 + 1, h);
        long sx = 0, sy = 0, n = 0;

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                if (!IsCyan(frame, x, y)) { continue; }
                sx += x;
                sy += y;
                n++;
            }
        }

        if (n == 0) { cx = cy = 0; return false; }
        cx = (double)sx / n;
        cy = (double)sy / n;
        return true;
    }

    private static (int clearance, string blockedBy) RayClearance(
        RoiFrame frame, SpatialOptions o, int ax, int ay, double heading)
    {
        double sx = Math.Sin(heading * Math.PI / 180), sy = -Math.Cos(heading * Math.PI / 180);
        for (int t = 2; t < o.MaxRayPx; t++)
        {
            int x = (int)Math.Round(ax + sx * t), y = (int)Math.Round(ay + sy * t);
            if (x < o.X0 || x >= o.X1 || y < o.Y0 || y >= o.Y1) { return (t, "edge"); }
            if (IsVeg(frame, x, y)) { return (t, "veg"); }
            if (!IsRoad(frame, x, y) && Luma(frame, x, y) < 40) { return (t, "void"); }
        }
        return (o.MaxRayPx, "clear");
    }

    private static (double dirDeg, int clearance) FindOpenDirection(
        RoiFrame frame, SpatialOptions o, int ax, int ay, double heading)
    {
        double bestDir = 0;
        int bestClear = -1;
        for (int d = -180; d <= 180; d += 15)
        {
            (int clearance, _) = RayClearance(frame, o, ax, ay, (heading + d + 360) % 360);
            if (clearance > bestClear) { bestClear = clearance; bestDir = d; }
        }
        return (bestDir, bestClear);
    }

    private static readonly (int Dx, int Dy)[] Neighbors = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private static (byte R, byte G, byte B) Px(RoiFrame frame, int x, int y)
    {
        int offset = y * frame.Stride + x * 4;
        ReadOnlySpan<byte> span = frame.Bgra.Span;
        return (span[offset + 2], span[offset + 1], span[offset]);
    }

    private static double Luma(RoiFrame frame, int x, int y)
    {
        (byte r, byte g, byte b) = Px(frame, x, y);
        return (r + g + b) / 3.0;
    }

    private static bool IsCream(RoiFrame frame, int x, int y)
    {
        (byte r, byte g, byte b) = Px(frame, x, y);
        return r > 240 && g is > 205 and < 250 && b is > 95 and < 200;
    }

    private static bool IsCyan(RoiFrame frame, int x, int y)
    {
        (byte r, byte g, byte b) = Px(frame, x, y);
        return b > 150 && g > 140 && r < 140 && b >= r + 50;
    }

    private static bool IsRoad(RoiFrame frame, int x, int y)
    {
        (byte r, byte g, byte b) = Px(frame, x, y);
        double lum = (r + g + b) / 3.0;
        return lum is >= 55 and <= 135 && Math.Abs(r - g) < 28 && Math.Abs(g - b) < 34;
    }

    private static bool IsVeg(RoiFrame frame, int x, int y)
    {
        (byte r, byte g, byte b) = Px(frame, x, y);
        return g > r + 12 && g > b + 12 && g > 45;
    }

    private static double DegOf(double dx, double dy) => (Math.Atan2(dx, -dy) * 180 / Math.PI + 360) % 360;

    // C#取模对负数保留符号，负角要先补回一圈才能折到±180
    private static double Wrap(double a)
    {
        double r = (a + 180) % 360;
        if (r < 0) { r += 360; }
        return r - 180;
    }
}
