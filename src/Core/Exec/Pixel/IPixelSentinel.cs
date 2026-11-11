using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Pixel;

// hsv区间，H/S/V均为0~1归一化值，下界大于上界表示跨0环绕（哨兵需要）
public readonly record struct HsvRange(
    double HMin, double HMax, double SMin, double SMax, double VMin, double VMax)
{
    public bool Contains(double h, double s, double v) =>
        HueOk(h) && s >= SMin && s <= SMax && v >= VMin && v <= VMax;

    public bool HueOk(double h) => HMin <= HMax
        ? h >= HMin && h <= HMax
        : h >= HMin || h <= HMax;

    // 分量不足三元组时退化成不命中，校验已挡住这种写法，漏检也不该让哨兵恒真
    public static HsvRange FromArrays(double[] min, double[] max) =>
        min.Length == 3 && max.Length == 3
            ? new HsvRange(min[0], max[0], min[1], max[1], min[2], max[2])
            : default;
}

// 扫描规格：信号ID+帧内矩形+区间，帧恒定整帧所以裁剪由调用方给定
public readonly record struct PixelSpec(string SignalId, PixelRect Roi, HsvRange Range);

// 像素哨兵命中：信号ID+命中像素数+占ROI总像素的比
public readonly record struct PixelHit(string SignalId, int Matches, double Ratio);

// 像素哨兵契约锚点：零模型权重，运行期每tick常看（见DependencyCatalog.pixel_sentinel）
public interface IPixelSentinel
{
    string Id { get; }
    bool Available { get; }
    PixelHit Detect(RoiFrame frame, PixelSpec spec);
}

// 测试桩：永远零命中，Available=false
public sealed class StubPixelSentinel : IPixelSentinel
{
    public string Id => "pixel_sentinel";
    public bool Available => false;

    public PixelHit Detect(RoiFrame frame, PixelSpec spec) => new(spec.SignalId, 0, 0.0);
}
