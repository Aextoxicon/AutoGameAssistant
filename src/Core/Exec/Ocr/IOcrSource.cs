using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Ocr;

// 一行OCR结果与全帧像素包围盒
public readonly record struct OcrBox(string Text, double X, double Y, double Width, double Height)
{
    public double CenterX => X + (Width / 2);

    public double CenterY => Y + (Height / 2);

    // 行框换归一化区域，锚点写入IR与输出都走这一处
    public double[] ToPct(int frameWidth, int frameHeight) =>
        PixelRect.PctFromPixels(X, Y, Width, Height, frameWidth, frameHeight);
}

// OCR调用参数，ROI全零表示整帧
public readonly record struct OcrReadSpec(string? Lang, int X, int Y, int W, int H)
{
    public static OcrReadSpec Whole => new(null, 0, 0, 0, 0);

    public bool HasRoi => W > 0 && H > 0;
}

// 文本，置信度，所属ROI与全帧位置
public readonly record struct OcrLine(string RoiId, string Text, double Confidence, OcrBox Box);

// 真实实现走Windows.Media.Ocr（见DependencyCatalog.win_media_ocr）
public interface IOcrSource
{
    string Id { get; }
    bool Available { get; }
    IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec);
}

// 符号串与单字母行缺少可点击词，纯数字行需保留给HUD读数
public static class OcrNoise
{
    // 一行里符号占比超此值即判噪声
    public const double MaxSymbolRatio = 0.2;

    public static bool IsNoise(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length > 0 && IsDecoration(trimmed[^1])) { trimmed = trimmed[..^1].TrimEnd(); }

        int letters = 0;
        int symbols = 0;
        int visible = 0;
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c)) { continue; }
            visible++;
            if (char.IsLetter(c)) { letters++; continue; }
            if (char.IsDigit(c)) { continue; }
            symbols++;
        }

        if (visible == 0) { return true; }
        if (symbols > visible * MaxSymbolRatio) { return true; }
        // 只有单个字符的行多半是UI图形被读成了字，锚点不会用单字
        return visible == 1 && letters == 1;
    }

    // 行尾的百分号冒号这类是读数装饰，不算噪声符号
    private static bool IsDecoration(char c) => c is '%' or ':' or '：' or '!' or '?' or '。' or '…';

    public static IReadOnlyList<OcrLine> Filter(IReadOnlyList<OcrLine> lines)
    {
        List<OcrLine> kept = [];
        foreach (OcrLine line in lines)
        {
            if (!IsNoise(line.Text)) { kept.Add(line); }
        }

        return kept;
    }
}

// 写死返回"40"，Available=false，真实现见RealOcrSource
public sealed class FakeOcrSource : IOcrSource
{
    public string Id => "win_media_ocr";
    public bool Available => false;

    public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec) =>
        [new OcrLine(frame.RoiId, "40", 1.0, new OcrBox("40", 0, 0, 0, 0))];
}
