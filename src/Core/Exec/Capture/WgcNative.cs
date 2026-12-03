using System;
using System.Runtime.InteropServices;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Core.Exec.Capture;

// 哨兵探测的ABI，字段顺序对齐PixelRect+HsvRange，均为blittable定长结构
// SignalId是托管字符串，不进ABI，由调用方按spec原样回填
[StructLayout(LayoutKind.Sequential)]
internal readonly struct NativeProbeSpec
{
    public readonly int RoiX;
    public readonly int RoiY;
    public readonly int RoiW;
    public readonly int RoiH;
    public readonly double HMin;
    public readonly double HMax;
    public readonly double SMin;
    public readonly double SMax;
    public readonly double VMin;
    public readonly double VMax;

    public NativeProbeSpec(PixelRect roi, HsvRange range)
    {
        RoiX = roi.X;
        RoiY = roi.Y;
        RoiW = roi.W;
        RoiH = roi.H;
        HMin = range.HMin;
        HMax = range.HMax;
        SMin = range.SMin;
        SMax = range.SMax;
        VMin = range.VMin;
        VMax = range.VMax;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct NativeProbeResult
{
    public readonly int Matches;
    public readonly double Ratio;
    public readonly double CentroidX;
    public readonly double CentroidY;

    public NativeProbeResult(int matches, double ratio, double centroidX = 0, double centroidY = 0)
    {
        Matches = matches;
        Ratio = ratio;
        CentroidX = centroidX;
        CentroidY = centroidY;
    }

    public PixelHit ToHit(string signalId) => new(signalId, Matches, Ratio, CentroidX, CentroidY);
}

// WGC薄DLL的绑定(wgc_capture.dll，见native/wgc_capture)
internal static class WgcNative
{
    internal const string Dll = "wgc_capture";

    // 日志开关，跟随trace落盘状态，进程级设置一次
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void wgc_set_verbose(int enabled);

    // 为窗口创建并开始捕获会话，返回不透明句柄，失败返回Zero
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr wgc_create(IntPtr hwnd);

    // 返回1有帧/0无帧
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int wgc_frame_meta(
        IntPtr session, out int outWidth, out int outHeight, out int outStride, out ulong outTimestampMs);

    // 降级为失败截图/离线诊断专用
    // 成功返回>0字节数，无新帧返回0，缓冲不足返回-所需字节数
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int wgc_read_bgra(
        IntPtr session, IntPtr outBgra, int outCapacity,
        out int outWidth, out int outHeight, out int outStride, out ulong outTimestampMs);

    // 探测DLL是否导出指定符号，缺下沉导出时给出明确降级提示而不是运行期抛
    internal static bool HasExport(string name)
    {
        if (!NativeLibrary.TryLoad(Dll, out IntPtr handle)) { return false; }
        try { return NativeLibrary.TryGetExport(handle, name, out _); }
        finally { NativeLibrary.Free(handle); }
    }

    // 释放捕获会话
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void wgc_release(IntPtr session);

    // 专线投递帧计数（用于测实际FPS）
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong wgc_frame_count(IntPtr session);

    // 对外部BGRA帧做OCR（离线诊断/合成帧用）
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern unsafe int wgc_ocr(
        byte* bgra, int w, int h, int stride,
        int rx, int ry, int rw, int rh,
        byte* lang, byte* outJson, int outCap);

    // 对会话内最新帧做OCR（热路径用）
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern unsafe int wgc_ocr_session(
        IntPtr session, int rx, int ry, int rw, int rh,
        byte* lang, byte* outJson, int outCap);

    // 按ROI+HSV区间扫描最新帧，命中数占比写result，无帧返回0，成功返回1
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int wgc_probe(IntPtr session, in NativeProbeSpec spec, out NativeProbeResult result);
}
