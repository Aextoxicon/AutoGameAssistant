using AutoGameAssistant.Core.Exec.Capture;
using Xunit;

namespace AutoGameAssistant.Tests;

// WGC后端在本沙箱/CI无原生DLL，就算DLL存在也无法捕获窗口，测试仅验证构造与ReadRoi不抛异常，且不可用时返回空帧
// 无论DLL是否存在，构造与ReadRoi都不得抛异常，且不可用时返回空帧
public class WgcCaptureTests
{
    [Fact]
    public void Construct_WithNullHandle_NeverThrows_AndReportsUnavailable()
    {
        WgcCaptureBackend backend = new(IntPtr.Zero);

        Assert.False(backend.Available);
        Assert.Equal("wgc_capture", backend.Id);
    }

    [Fact]
    public void ReadRoi_WhenUnavailable_ReturnsEmptyFrame()
    {
        using var backend = new WgcCaptureBackend(IntPtr.Zero);

        RoiFrame frame = backend.ReadRoi("c3", 0);

        Assert.Equal(0, frame.Bgra.Length);
        Assert.Equal("c3", frame.RoiId);
    }
}
