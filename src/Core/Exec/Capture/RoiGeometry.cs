namespace AutoGameAssistant.Core.Exec.Capture;

// 帧内像素矩形，右下角不含
public readonly record struct PixelRect(int X, int Y, int W, int H)
{
    public bool IsEmpty => W <= 0 || H <= 0;

    public static PixelRect Whole(int width, int height) => new(0, 0, width, height);

    // 百分比ROI换算成像素，向外取整并夹在帧内，宁可多裁不肯漏
    public static PixelRect FromPct(IReadOnlyList<double> pct, int width, int height)
    {
        if (pct.Count < 4 || width <= 0 || height <= 0) { return default; }

        int x0 = (int)Math.Floor(Math.Clamp(pct[0], 0.0, 1.0) * width);
        int y0 = (int)Math.Floor(Math.Clamp(pct[1], 0.0, 1.0) * height);
        int x1 = (int)Math.Ceiling(Math.Clamp(pct[0] + pct[2], 0.0, 1.0) * width);
        int y1 = (int)Math.Ceiling(Math.Clamp(pct[1] + pct[3], 0.0, 1.0) * height);

        x0 = Math.Clamp(x0, 0, width);
        y0 = Math.Clamp(y0, 0, height);
        x1 = Math.Clamp(x1, x0, width);
        y1 = Math.Clamp(y1, y0, height);
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    // 归一化表示，跨分辨率/宽高比比对时用
    public double[] ToPct(int width, int height)
    {
        if (width <= 0 || height <= 0) { return []; }
        return
        [
            Math.Round((double)X / width, 4),
            Math.Round((double)Y / height, 4),
            Math.Round((double)W / width, 4),
            Math.Round((double)H / height, 4)
        ];
    }
}
