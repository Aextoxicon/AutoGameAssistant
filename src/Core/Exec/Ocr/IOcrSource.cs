using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Ocr;

// 一行OCR结果与全帧像素包围盒
public readonly record struct OcrBox(string Text, double X, double Y, double Width, double Height);

// OCR调用参数，ROI全零表示整帧
public readonly record struct OcrReadSpec(string? Lang, int X, int Y, int W, int H)
{
    public static OcrReadSpec Whole => new(null, 0, 0, 0, 0);

    public bool HasRoi => W > 0 && H > 0;
}

// 一行OCR结果：文本、置信度、所属ROI与全帧位置
public readonly record struct OcrLine(string RoiId, string Text, double Confidence, OcrBox Box);

// OCR契约锚点：真实实现走Windows.Media.Ocr（见DependencyCatalog.win_media_ocr）
public interface IOcrSource
{
    string Id { get; }
    bool Available { get; }
    IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec);
}

// 测试桩：写死返回"40"，Available=false，真实现见RealOcrSource
public sealed class FakeOcrSource : IOcrSource
{
    public string Id => "win_media_ocr";
    public bool Available => false;

    public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec) =>
        [new OcrLine(frame.RoiId, "40", 1.0, new OcrBox("40", 0, 0, 0, 0))];
}
