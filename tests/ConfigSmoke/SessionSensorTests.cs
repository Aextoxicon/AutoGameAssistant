using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Tests;

// 本机CI没有真会话，只锁无session时的边界
public class SessionSensorTests
{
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
