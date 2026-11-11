using System;
using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Pixel;

// 调native的wgc_probe按ROI扫描会话帧仓，只回传命中数与占比
// 帧内像素不进托管，frame参数只为满足契约
public sealed class SessionPixelSentinel : IPixelSentinel
{
    private readonly IntPtr _session;

    public SessionPixelSentinel(IntPtr session)
    {
        _session = session;
    }

    public string Id => "pixel_sentinel";

    public bool Available => _session != IntPtr.Zero && WgcNative.HasExport("wgc_probe");

    public PixelHit Detect(RoiFrame frame, PixelSpec spec)
    {
        NativeProbeSpec native = new(spec.Roi, spec.Range);
        return WgcNative.wgc_probe(_session, in native, out NativeProbeResult result) == 1
            ? result.ToHit(spec.SignalId)
            : new PixelHit(spec.SignalId, 0, 0.0);
    }
}
