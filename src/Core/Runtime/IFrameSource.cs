using System.Globalization;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 取帧源接口：每tick返回一拍观测
public interface IFrameSource
{
    IReadOnlyList<Observation> Next(long tick);

    // 最近一拍的元素表，点击类动作要从这里取框中心
    ObservationFrame? LastFrame => null;

    // 最近一拍的原始图像，失败落盘时存证用，空帧或合成帧源给null
    RoiFrame? LastImage => null;
}

// 测试桩：合成递减distance，让最小闭环无需真实捕获即可跑
public sealed class FakeFrameSource : IFrameSource
{
    public IReadOnlyList<Observation> Next(long tick)
    {
        long distance = 40 - tick;
        return
        [
            new Observation("distance", distance.ToString(CultureInfo.InvariantCulture), State.Success),
            new Observation("focus", "1", State.Success),
            new Observation("capture_ok", "1", State.Success)
        ];
    }
}
