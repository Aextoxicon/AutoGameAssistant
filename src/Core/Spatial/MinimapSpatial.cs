using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Spatial;

// 小地图空间读数：朝向取小箭头头部，目标取青色点，ClearancePx为沿朝向射线撞到不可走像素的距离
public sealed record SpatialReading(
    double Heading,
    double? Bearing,
    double? Err,
    double AlongPx,
    double? LateralPx,
    int ClearancePx,
    string BlockedBy,
    double OpenDirDeg,
    int OpenClearancePx,
    double? TargetX = null,
    double? TargetY = null);

public sealed record SpatialOptions(
    int X0 = 30,
    int Y0 = 30,
    int X1 = 250,
    int Y1 = 250,
    double GainDegPerPx = 0.10,
    double TolDeg = 12.0,
    int MaxRayPx = 70,
    int ArrowMinPixels = 120,
    int ArrowMaxPixels = 400,
    int ArrowMaxBox = 32,
    double? PreferredTargetX = null,
    double? PreferredTargetY = null);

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
        double? targetX = null, targetY = null;

        if (TryCentroidCyan(frame, options, out double cx, out double cy))
        {
            bearing = DegOf(cx - x, cy - y);
            double sx = Math.Sin(heading * Math.PI / 180), sy = -Math.Cos(heading * Math.PI / 180);
            double vx = cx - x, vy = cy - y;
            along = vx * sx + vy * sy;
            lateral = vx * -sy + vy * sx;
            err = Wrap(bearing.Value - heading);
            targetX = cx; targetY = cy;
        }

        (int clearance, string blockedBy) = RayClearance(frame, options, x, y, heading);
        (double openDir, int openClear) = FindOpenDirection(frame, options, x, y, heading);

        return new SpatialReading(heading, bearing, err, along, lateral, clearance, blockedBy, openDir, openClear, targetX, targetY);
    }

    // 误差大先转；只有植被这种确定障碍算挡，圆形地图外的黑边不可判
    public static string Decide(SpatialReading reading, SpatialOptions options)
    {
        if (reading.Err is { } err && Math.Abs(err) > options.TolDeg) { return "turn"; }
        if (reading.Bearing is null) { return "turn_to_open"; }
        double need = reading.AlongPx > 0 ? Math.Max(8, reading.AlongPx * 0.6) : 8;
        bool blocked = reading.BlockedBy == "veg" && reading.ClearancePx < need;
        return blocked ? "turn_to_open" : "walk";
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
        int rw = x1 - x0;

        var visited = new bool[rw * (y1 - y0)];
        var stack = new Stack<int>();
        var comps = new List<(int count, double cx, double cy)>();

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int idx = (y - y0) * rw + (x - x0);
                if (visited[idx] || !IsCream(frame, x, y)) { continue; }

                int count = 0;
                long sx = 0, sy = 0;
                int minX = x, maxX = x, minY = y, maxY = y;
                visited[idx] = true;
                stack.Push(idx);

                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int py = cur / rw + y0;
                    int px = cur % rw + x0;
                    count++;
                    sx += px;
                    sy += py;
                    if (px < minX) { minX = px; }
                    if (px > maxX) { maxX = px; }
                    if (py < minY) { minY = py; }
                    if (py > maxY) { maxY = py; }

                    foreach ((int dx, int dy) in Neighbors)
                    {
                        int nx = px + dx, ny = py + dy;
                        if (nx < x0 || nx >= x1 || ny < y0 || ny >= y1) { continue; }
                        int nidx = (ny - y0) * rw + (nx - x0);
                        if (visited[nidx] || !IsCream(frame, nx, ny)) { continue; }
                        visited[nidx] = true;
                        stack.Push(nidx);
                    }
                }

                if (count < 8) { continue; }
                if (maxX - minX + 1 > o.ArrowMaxBox || maxY - minY + 1 > o.ArrowMaxBox) { continue; }
                comps.Add((count, (double)sx / count, (double)sy / count));
            }
        }

        // 游戏图标的大三角头和小梯形尾是分离的两块，尾质心指向头质心即朝向
        comps.Sort((a, b) => b.count.CompareTo(a.count));
        if (comps.Count < 2) { return null; }

        var head = comps[0];
        var tail = comps[1];
        if (head.count < o.ArrowMinPixels || head.count > o.ArrowMaxPixels) { return null; }
        if (tail.count >= head.count / 2) { return null; }

        double hdx = head.cx - tail.cx, hdy = head.cy - tail.cy;
        double dist = Math.Sqrt(hdx * hdx + hdy * hdy);
        if (dist < 3 || dist > 30) { return null; }

        return ((int)Math.Round(head.cx), (int)Math.Round(head.cy), DegOf(hdx, hdy));
    }

    private static bool TryCentroidCyan(RoiFrame frame, SpatialOptions o, out double cx, out double cy)
    {
        int w = frame.Width, h = frame.Height;
        int x0 = Math.Clamp(o.X0, 0, w - 1), x1 = Math.Clamp(o.X1, x0 + 1, w);
        int y0 = Math.Clamp(o.Y0, 0, h - 1), y1 = Math.Clamp(o.Y1, y0 + 1, h);
        int rw = x1 - x0;

        var visited = new bool[rw * (y1 - y0)];
        var comps = new List<(int n, int minX, int minY, int maxX, int maxY, long sx, long sy)>();
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int idx = (y - y0) * rw + (x - x0);
                if (visited[idx] || !IsCyan(frame, x, y)) { continue; }
                visited[idx] = true;
                var stack = new Stack<int>();
                stack.Push(idx);
                int n = 0, minX = x, maxX = x, minY = y, maxY = y;
                long sx = 0, sy = 0;
                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int px = cur % rw + x0, py = cur / rw + y0;
                    n++; sx += px; sy += py;
                    if (px < minX) { minX = px; }
                    if (px > maxX) { maxX = px; }
                    if (py < minY) { minY = py; }
                    if (py > maxY) { maxY = py; }
                    foreach ((int dx, int dy) in Neighbors)
                    {
                        int nx = px + dx, ny = py + dy;
                        if (nx < x0 || nx >= x1 || ny < y0 || ny >= y1) { continue; }
                        int ni = (ny - y0) * rw + (nx - x0);
                        if (visited[ni] || !IsCyan(frame, nx, ny)) { continue; }
                        visited[ni] = true;
                        stack.Push(ni);
                    }
                }
                comps.Add((n, minX, minY, maxX, maxY, sx, sy));
            }
        }

        if (comps.Count == 0) { cx = cy = 0; return false; }

        // 相邻碎块合为一簇；地图左上角青色UI条又长又扁，目标标记是紧凑点簇
        int[] parent = Enumerable.Range(0, comps.Count).ToArray();
        static int FindRoot(int[] p, int i)
        {
            while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; }
            return i;
        }
        for (int i = 0; i < comps.Count; i++)
        {
            for (int j = i + 1; j < comps.Count; j++)
            {
                var a = comps[i]; var b = comps[j];
                int dx = Math.Max(0, Math.Max(a.minX - b.maxX, b.minX - a.maxX));
                int dy = Math.Max(0, Math.Max(a.minY - b.maxY, b.minY - a.maxY));
                if (dx <= 12 && dy <= 12) { parent[FindRoot(parent, j)] = FindRoot(parent, i); }
            }
        }

        var groups = new Dictionary<int, (int n, int minX, int minY, int maxX, int maxY, long sx, long sy)>();
        for (int i = 0; i < comps.Count; i++)
        {
            int root = FindRoot(parent, i);
            var c = comps[i];
            if (!groups.TryGetValue(root, out var g)) { g = c; }
            else
            {
                g = (g.n + c.n, Math.Min(g.minX, c.minX), Math.Min(g.minY, c.minY),
                     Math.Max(g.maxX, c.maxX), Math.Max(g.maxY, c.maxY), g.sx + c.sx, g.sy + c.sy);
            }
            groups[root] = g;
        }

        bool hasPref = o.PreferredTargetX is not null && o.PreferredTargetY is not null;
        double prefX = o.PreferredTargetX ?? 0, prefY = o.PreferredTargetY ?? 0;
        double bestScore = double.NegativeInfinity;
        (double x, double y) best = (0, 0);
        foreach (var g in groups.Values)
        {
            int bw = g.maxX - g.minX + 1, bh = g.maxY - g.minY + 1;
            if (g.n < 20 || Math.Max(bw, bh) > 40 || Math.Max(bw, bh) > 2 * Math.Min(bw, bh)) { continue; }
            double gx = (double)g.sx / g.n, gy = (double)g.sy / g.n;
            // 跟踪上一拍的目标：靠近旧目标的分更高，远离的按像素数兜底
            double dist = Math.Sqrt((gx - prefX) * (gx - prefX) + (gy - prefY) * (gy - prefY));
            double score = hasPref && dist <= 70 ? 10000 - dist : g.n;
            if (score > bestScore) { bestScore = score; best = (gx, gy); }
        }

        if (double.IsNegativeInfinity(bestScore)) { cx = cy = 0; return false; }
        cx = best.x; cy = best.y;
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
