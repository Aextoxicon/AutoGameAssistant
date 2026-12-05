using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Tests;

// 本机CI没有真会话，只锁无session时的边界
// 真帧下的native扫描语义由native侧static_assert与行为验证覆盖
public class SessionSensorTests
{
    [Fact]
    public void SessionPixelSentinel_WithoutSession_ReportsUnavailable()
    {
        Assert.False(new SessionPixelSentinel(IntPtr.Zero).Available);
    }

    [Fact]
    public void CaptureBackend_WithoutSession_TryGetMetaReturnsFalse()
    {
        using var capture = new WgcCaptureBackend(IntPtr.Zero);

        Assert.False(capture.TryGetMeta(out int w, out int h, out int stride, out ulong ts));
        Assert.Equal(0, w);
        Assert.Equal(0, h);
        Assert.Equal(0, stride);
        Assert.Equal(0UL, ts);
    }
}
