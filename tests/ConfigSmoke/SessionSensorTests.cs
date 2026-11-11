using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Runtime;
using AutoGameAssistant.Core.Model;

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
    public void SessionOcrSource_WithoutSession_ReportsUnavailableAndEmpty()
    {
        var ocr = new SessionOcrSource(IntPtr.Zero);

        Assert.False(ocr.Available);
        Assert.Empty(ocr.ReadBoxes(OcrReadSpec.Whole));
    }

    [Fact]
    public void NativeSessionFrameSource_NoFrame_ReportsCaptureFailAndOcrWarn()
    {
        using var capture = new WgcCaptureBackend(IntPtr.Zero);
        var source = new NativeSessionFrameSource(
            Config(), capture, new SessionOcrSource(IntPtr.Zero),
            new SessionPixelSentinel(IntPtr.Zero), 16, 16);

        IReadOnlyList<Observation> observations = source.Next(0);

        Assert.Equal(State.Fail, observations[0].Tri);
        Assert.Equal(HealthGate.CaptureSignal, observations[0].SignalId);
        Assert.Equal(State.Warn, observations[1].Tri);
        Assert.Equal(HealthGate.OcrSignal, observations[1].SignalId);
        Assert.Null(source.LastFrame);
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

    private static GameConfig Config() => new()
    {
        CoordinateTable = new CoordinateTable(),
        SemanticTable = []
    };
}
