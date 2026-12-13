using System;
using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core.Exec.Capture;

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
}
