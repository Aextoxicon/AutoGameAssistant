using System.Text.Encodings.Web;
using System.Text.Json;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Vision;

namespace AutoGameAssistant.Core.Spatial;

// 小地图空间读数:朝向取小箭头头部，目标取青色点，ClearancePx为沿朝向射线撞到不可走像素的距离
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

// 地面分类带:名字用于blocked_by,blocked=false只标注不挡路
public sealed record GroundBand(string Name, HsvBand Band, bool Blocked);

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
    double? PreferredTargetY = null,
    int MarkerX0 = 150,
    int MarkerY0 = 350,
    int MarkerX1 = 1500,
    int MarkerY1 = 950)
{
    public HsvBand ArrowBand { get; init; } = HsvBand.Cream;
    public HsvBand TargetBand { get; init; } = HsvBand.Cyan;
    // 多方向箭头模板(灰度字节+朝向角)
    public IReadOnlyList<(byte[] Gray, double Deg)> ArrowTemplates { get; init; } = [];
    public double ArrowTemplateMinScore { get; init; } = 0.7;
    public byte[]? MarkerTemplate { get; init; }
    public int MarkerTemplateW { get; init; } = 34;
    public int MarkerTemplateH { get; init; } = 34;
    public double MarkerMinScore { get; init; } = 0.6;
    public IReadOnlyList<GroundBand> GroundBands { get; init; } = [];
    public bool UseMarker { get; init; }
}

// 纯像素计算，不含IO，坐标沿用整帧像素，ROI由SpatialOptions给出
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

    // 误差大先转，障碍由配置的blocked带判定，无配置时退回内置植被
    public static string Decide(SpatialReading reading, SpatialOptions options)
    {
        if (reading.Err is { } err && Math.Abs(err) > options.TolDeg) { return "turn"; }
        if (reading.Bearing is null) { return "turn_to_open"; }
        double need = reading.AlongPx > 0 ? Math.Max(8, reading.AlongPx * 0.6) : 8;
        bool blocked = IsBlocked(reading.BlockedBy, options) && reading.ClearancePx < need;
        return blocked ? "turn_to_open" : "walk";
    }

    private static bool IsBlocked(string label, SpatialOptions options)
    {
        foreach (GroundBand band in options.GroundBands)
        {
            if (band.Blocked && string.Equals(band.Name, label, StringComparison.Ordinal)) { return true; }
        }
        // 无配置时沿用内置植被判据，保证未配spatial的plan行为不变
        return options.GroundBands.Count == 0 && label == "veg";
    }

    public static int TurnDx(double errDeg, double gainDegPerPx)
    {
        double gain = gainDegPerPx == 0 ? 0.10 : gainDegPerPx;
        return (int)Math.Round(Math.Clamp(errDeg / gain, -2000, 2000));
    }

    // 九宫格转向:目标在左列转视角向左，右列向右，中列下格整个人掉头，中列上两格直走
    public static string GridTurn(double tx, double ty, int x0, int y0, int x1, int y1)
    {
        double wx = (x1 - x0) / 3.0, wy = (y1 - y0) / 3.0;
        int col = tx < x0 + wx ? 0 : tx >= x0 + 2 * wx ? 2 : 1;
        int row = ty < y0 + wy ? 0 : ty >= y0 + 2 * wy ? 2 : 1;
        if (col == 0) { return "turn_left"; }
        if (col == 2) { return "turn_right"; }
        return row == 2 ? "uturn" : "ahead";
    }

    // 不依赖箭头朝向，只按青圈目标位置出读数，供walk_to在箭头无法识别时走九宫格模式
    public static SpatialReading? MeasureGrid(RoiFrame frame, SpatialOptions o)
    {
        if (!TryCentroidCyan(frame, o, out double cx, out double cy)) { return null; }
        return new SpatialReading(0, null, null, 0, null, o.MaxRayPx, "grid", 0, 0, cx, cy);
    }

    // 主画面目标标记模式:模板匹配灰度双环标记，供屏幕九宫格转向
    public static SpatialReading? MeasureMarker(RoiFrame frame, SpatialOptions o)
    {
        if (o.MarkerTemplate is null) { return null; }
        if (!VisionNative.Match(frame.Bgra, frame.Width, frame.Height, frame.Stride,
            o.MarkerTemplate, o.MarkerTemplateW, o.MarkerTemplateH,
            o.MarkerX0, o.MarkerY0, o.MarkerX1 - o.MarkerX0, o.MarkerY1 - o.MarkerY0,
            o.MarkerMinScore, out double cx, out double cy, out double score)) { return null; }
        // 模板匹配假阳性多:验证环上多点为浅青白（R/G/B都高且B>=R），排除场景蓝环与光晕
        int ix = (int)Math.Round(cx), iy = (int)Math.Round(cy), ring = o.MarkerTemplateW / 2 - 2;
        int hit = 0;
        for (int a = 0; a < 12; a++)
        {
            double rad = a * Math.PI / 6;
            (byte r, byte g, byte b) = Px(frame,
                ix + (int)Math.Round(ring * Math.Cos(rad)),
                iy + (int)Math.Round(ring * Math.Sin(rad)));
            if (r > 150 && g > 190 && b > 190 && b >= r - 10) { hit++; }
        }
        if (hit < 4) { return null; }
        return new SpatialReading(0, null, null, 0, null, (int)Math.Round(score * 1000), "marker", 0, 0, cx, cy);
    }

    // 在主画面里找指定颜色的目标圈:双环裂解成邻近碎块,按近邻合并取最大紧凑簇质心
    public static (double cx, double cy)? FindTargetRing(
        RoiFrame frame, HsvBand band, int x0, int y0, int x1, int y1, int minArea = 12, double mergeDist = 60, int maxBox = 55)
    {
        var found = VisionNative.Components(frame.Bgra, frame.Width, frame.Height, frame.Stride,
            x0, y0, x1 - x0, y1 - y0, band, minArea, 48);
        var comps = new List<(int n, int minX, int minY, int maxX, int maxY, long sx, long sy)>();
        foreach (NativeComponent c in found)
        {
            if (c.MaxX - c.MinX + 1 > maxBox || c.MaxY - c.MinY + 1 > maxBox) { continue; }
            comps.Add((c.Area, c.MinX, c.MinY, c.MaxX, c.MaxY,
                (long)Math.Round(c.Cx * c.Area), (long)Math.Round(c.Cy * c.Area)));
        }
        if (comps.Count == 0) { return null; }

        int[] parent = Enumerable.Range(0, comps.Count).ToArray();
        static int Root(int[] p, int i)
        {
            while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; }
            return i;
        }
        for (int i = 0; i < comps.Count; i++)
        {
            for (int j = i + 1; j < comps.Count; j++)
            {
                var a = comps[i]; var b = comps[j];
                double dx = Math.Max(0, Math.Max(a.minX - b.maxX, b.minX - a.maxX));
                double dy = Math.Max(0, Math.Max(a.minY - b.maxY, b.minY - a.maxY));
                if (dx * dx + dy * dy <= mergeDist * mergeDist)
                {
                    parent[Root(parent, j)] = Root(parent, i);
                }
            }
        }

        var groups = new Dictionary<int, (int n, int minX, int minY, int maxX, int maxY, long sx, long sy)>();
        for (int i = 0; i < comps.Count; i++)
        {
            int root = Root(parent, i);
            var c = comps[i];
            if (!groups.TryGetValue(root, out var g)) { g = c; }
            else
            {
                g = (g.n + c.n, Math.Min(g.minX, c.minX), Math.Min(g.minY, c.minY),
                     Math.Max(g.maxX, c.maxX), Math.Max(g.maxY, c.maxY), g.sx + c.sx, g.sy + c.sy);
            }
            groups[root] = g;
        }

        double bestScore = double.NegativeInfinity;
        (double x, double y) best = (0, 0);
        foreach (var g in groups.Values)
        {
            int bw = g.maxX - g.minX + 1, bh = g.maxY - g.minY + 1;
            if (Math.Max(bw, bh) > maxBox + mergeDist) { continue; }
            double score = g.n;
            if (score > bestScore) { bestScore = score; best = ((double)g.sx / g.n, (double)g.sy / g.n); }
        }
        return double.IsNegativeInfinity(bestScore) ? null : best;
    }

    // 循线锚点:只取玩家前方的黄线簇,排除穿过玩家延伸到身后的那段,否则最远簇恒在身后导致一直掉头
    public static (bool found, double cx, double cy) FindGuideAnchor(
        RoiFrame frame, HsvBand band, int x0, int y0, int x1, int y1,
        double arrowX, double arrowY, int minPixels = 150, int maxBox = 200,
        double forwardTolerance = 15)
    {
        var found = VisionNative.Components(frame.Bgra, frame.Width, frame.Height, frame.Stride,
            x0, y0, x1 - x0, y1 - y0, band, minPixels, 64);
        double bestDist = double.NegativeInfinity;
        double bcx = 0, bcy = 0;
        foreach (NativeComponent c in found)
        {
            int bw = c.MaxX - c.MinX + 1, bh = c.MaxY - c.MinY + 1;
            if (Math.Max(bw, bh) > maxBox) { continue; }
            if (c.Cy > arrowY + forwardTolerance) { continue; }
            double ddx = c.Cx - arrowX, ddy = c.Cy - arrowY;
            double dist = Math.Sqrt(ddx * ddx + ddy * ddy);
            if (dist > bestDist)
            {
                bestDist = dist;
                bcx = c.Cx;
                bcy = c.Cy;
            }
        }
        return double.IsNegativeInfinity(bestDist) ? (false, 0, 0) : (true, bcx, bcy);
    }

    // 锚点相对玩家位置的方位角:0为正上(前),顺时针为正,供循线转向用
    public static double SteerErrDeg(double anchorX, double anchorY, double arrowX, double arrowY) =>
        DegOf(anchorX - arrowX, anchorY - arrowY);

    // 有符号循线误差:正为右,负为左,范围负180到正180,便于对称死区判定
    public static double SteerErrSignedDeg(double anchorX, double anchorY, double arrowX, double arrowY) =>
        Wrap(DegOf(anchorX - arrowX, anchorY - arrowY));

    // 真朝向循线误差:锚点方位减去小箭头朝向,正为右,范围负180到正180
    public static double HeadingErrorDeg(double anchorX, double anchorY, int arrowX, int arrowY, double heading) =>
        Wrap(DegOf(anchorX - arrowX, anchorY - arrowY) - heading);

    // 循线方向信号:正偏差右转R,负偏差左转L,进死区A
    public static string RouteSignal(double err, double deadzone) =>
        Math.Abs(err) <= deadzone ? "A" : err > 0 ? "R" : "L";

    // 视野目标圈方向信号:圈在中间列A,偏左L,偏右R
    public static string RouteSignalByCx(double cx, double width, double third) =>
        cx < third ? "L" : cx > width - third ? "R" : "A";

    public static (int ax, int ay, double heading)? FindArrow(RoiFrame frame, SpatialOptions o)
        => FindArrowByColor(frame, o) ?? FindArrowByTemplates(frame, o);

    private static (int ax, int ay, double heading)? FindArrowByColor(RoiFrame frame, SpatialOptions o)
    {
        var found = VisionNative.Components(frame.Bgra, frame.Width, frame.Height, frame.Stride,
            o.X0, o.Y0, o.X1 - o.X0, o.Y1 - o.Y0, o.ArrowBand, 8, 32);
        var comps = new List<(int count, double cx, double cy)>();
        foreach (NativeComponent c in found)
        {
            if (c.MaxX - c.MinX + 1 > o.ArrowMaxBox || c.MaxY - c.MinY + 1 > o.ArrowMaxBox) { continue; }
            comps.Add((c.Area, c.Cx, c.Cy));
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

    // 多方向模板匹配:逐张匹配取最高分,得分即朝向;颜色带抓不到箭头时兜底
    public static (int ax, int ay, double heading)? FindArrowByTemplates(RoiFrame frame, SpatialOptions o)
    {
        if (o.ArrowTemplates.Count == 0) { return null; }
        int tw = (int)Math.Sqrt(o.ArrowTemplates[0].Gray.Length);
        int th = tw;
        if (tw <= 0 || tw * th != o.ArrowTemplates[0].Gray.Length) { return null; }
        double bestScore = o.ArrowTemplateMinScore;
        (int x, int y, double deg)? best = null;
        foreach (var (gray, deg) in o.ArrowTemplates)
        {
            if (!VisionNative.Match(frame.Bgra, frame.Width, frame.Height, frame.Stride, gray, tw, th,
                    o.X0, o.Y0, o.X1 - o.X0, o.Y1 - o.Y0, bestScore,
                    out double cx, out double cy, out double score)) { continue; }
            bestScore = score;
            best = ((int)Math.Round(cx), (int)Math.Round(cy), deg);
        }
        return best;
    }

    private static bool TryCentroidCyan(RoiFrame frame, SpatialOptions o, out double cx, out double cy)
    {
        var found = VisionNative.Components(frame.Bgra, frame.Width, frame.Height, frame.Stride,
            o.X0, o.Y0, o.X1 - o.X0, o.Y1 - o.Y0, o.TargetBand, 1, 128);
        var comps = new List<(int n, int minX, int minY, int maxX, int maxY, long sx, long sy)>();
        foreach (NativeComponent c in found)
        {
            comps.Add((c.Area, c.MinX, c.MinY, c.MaxX, c.MaxY,
                (long)Math.Round(c.Cx * c.Area), (long)Math.Round(c.Cy * c.Area)));
        }

        if (comps.Count == 0) { cx = cy = 0; return false; }

        // 相邻碎块合为一簇，地图左上角青色UI条又长又扁，目标标记是紧凑点簇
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
            // 跟踪上一拍的目标:靠近旧目标的分更高，远离的按像素数兜底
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

            (byte r, byte g, byte b) = Px(frame, x, y);
            if (o.GroundBands.Count > 0)
            {
                (double h, double s, double v) = RgbToHsv(r, g, b);
                foreach (GroundBand band in o.GroundBands)
                {
                    if (InBand(h, s, v, band.Band)) { return (t, band.Name); }
                }
                continue;
            }
            if (g > r + 12 && g > b + 12 && g > 45) { return (t, "veg"); }
            double lum = (r + g + b) / 3.0;
            bool road = lum is >= 55 and <= 135 && Math.Abs(r - g) < 28 && Math.Abs(g - b) < 34;
            if (!road && lum < 40) { return (t, "void"); }
        }
        return (o.MaxRayPx, "clear");
    }

    // RGB字节转OCV刻度HSV:H取0~179,S与V取0~255
    private static (double h, double s, double v) RgbToHsv(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == rf) { h = 60 * (((gf - bf) / d) % 6); }
            else if (max == gf) { h = 60 * ((bf - rf) / d + 2); }
            else { h = 60 * ((rf - gf) / d + 4); }
        }
        if (h < 0) { h += 360; }
        return (h / 2, d <= 0 ? 0 : d / max * 255, max * 255);
    }

    private static bool InBand(double h, double s, double v, HsvBand band) =>
        h >= band.HMin && h <= band.HMax &&
        s >= band.SMin && s <= band.SMax &&
        v >= band.VMin && v <= band.VMax;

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

    private static (byte R, byte G, byte B) Px(RoiFrame frame, int x, int y)
    {
        int offset = y * frame.Stride + x * 4;
        ReadOnlySpan<byte> span = frame.Bgra.Span;
        return (span[offset + 2], span[offset + 1], span[offset]);
    }

    // CLI的--spatial与MCP的aga_spatial共用同一份结果序列化
    public static string ToJson(SpatialReading reading, string action, int dx)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(
            stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", true);
            w.WriteString("action", action);
            w.WriteNumber("dx", dx);
            w.WriteNumber("heading", Math.Round(reading.Heading, 1));
            WriteOpt(w, "bearing", reading.Bearing);
            WriteOpt(w, "err", reading.Err);
            w.WriteNumber("along_px", Math.Round(reading.AlongPx, 1));
            WriteOpt(w, "lateral_px", reading.LateralPx);
            w.WriteNumber("clearance_px", reading.ClearancePx);
            w.WriteString("blocked_by", reading.BlockedBy);
            w.WriteNumber("open_dir_deg", reading.OpenDirDeg);
            w.WriteNumber("open_clearance_px", reading.OpenClearancePx);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteOpt(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } v) { writer.WriteNumber(name, Math.Round(v, 1)); }
        else { writer.WriteNull(name); }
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
