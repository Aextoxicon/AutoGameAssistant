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

    // 判定中心点是否落在本矩形内，边界左闭右开
    public bool ContainsCenter(double cx, double cy) =>
        cx >= X && cx < X + W && cy >= Y && cy < Y + H;

    // 像素坐标按帧尺寸归一化，四舍五入到四位并夹在帧内，宽高至少留一个最小正数
    public static double[] PctFromPixels(double x, double y, double w, double h, int frameWidth, int frameHeight)
    {
        if (frameWidth <= 0 || frameHeight <= 0) { return []; }

        double px = Math.Clamp(Math.Round(x / frameWidth, 4), 0, 1);
        double py = Math.Clamp(Math.Round(y / frameHeight, 4), 0, 1);
        double pw = Math.Clamp(Math.Round(w / frameWidth, 4), 0.0001, 1 - px);
        double ph = Math.Clamp(Math.Round(h / frameHeight, 4), 0.0001, 1 - py);
        return [px, py, pw, ph];
    }
}
