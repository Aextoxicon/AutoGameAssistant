using System.Runtime.InteropServices;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Tests;

// 锁定哨兵探测ABI的布局与转换，防止一侧改字段另一侧没跟上
// native侧wgc_capture.cpp用static_assert钉住同样的数字，两边必须一致
public class ProbeAbiTests
{
    [Fact]
    public void Spec_LayoutMatchesNativeStaticAssert()
    {
        Assert.Equal(64, Marshal.SizeOf<NativeProbeSpec>());
        Assert.Equal(0, Marshal.OffsetOf<NativeProbeSpec>(nameof(NativeProbeSpec.RoiX)).ToInt32());
        Assert.Equal(16, Marshal.OffsetOf<NativeProbeSpec>(nameof(NativeProbeSpec.HMin)).ToInt32());
    }

    [Fact]
    public void Result_LayoutMatchesNativeStaticAssert()
    {
        Assert.Equal(32, Marshal.SizeOf<NativeProbeResult>());
        Assert.Equal(0, Marshal.OffsetOf<NativeProbeResult>(nameof(NativeProbeResult.Matches)).ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<NativeProbeResult>(nameof(NativeProbeResult.Ratio)).ToInt32());
        Assert.Equal(16, Marshal.OffsetOf<NativeProbeResult>(nameof(NativeProbeResult.CentroidX)).ToInt32());
        Assert.Equal(24, Marshal.OffsetOf<NativeProbeResult>(nameof(NativeProbeResult.CentroidY)).ToInt32());
    }

    [Fact]
    public void Spec_FromCopiesRectAndRangeFieldByField()
    {
        PixelRect roi = new(3, 5, 20, 40);
        HsvRange range = new(0.95, 0.05, 0.6, 1.0, 0.6, 1.0);

        NativeProbeSpec spec = new(roi, range);

        Assert.Equal(3, spec.RoiX);
        Assert.Equal(5, spec.RoiY);
        Assert.Equal(20, spec.RoiW);
        Assert.Equal(40, spec.RoiH);
        Assert.Equal(0.95, spec.HMin);
        Assert.Equal(0.05, spec.HMax);
        Assert.Equal(0.6, spec.SMin);
        Assert.Equal(1.0, spec.SMax);
        Assert.Equal(0.6, spec.VMin);
        Assert.Equal(1.0, spec.VMax);
    }

    [Fact]
    public void Result_ToHitRestoresSignalIdAndCentroid()
    {
        NativeProbeResult result = new(7, 0.25, 12.5, 30.5);

        PixelHit hit = result.ToHit("red_alert");

        Assert.Equal("red_alert", hit.SignalId);
        Assert.Equal(7, hit.Matches);
        Assert.Equal(0.25, hit.Ratio);
        Assert.Equal(12.5, hit.CentroidX);
        Assert.Equal(30.5, hit.CentroidY);
    }
}
