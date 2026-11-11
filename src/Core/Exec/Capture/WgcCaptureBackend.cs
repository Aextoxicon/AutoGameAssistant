using System;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Exec.Capture;

// C++薄DLL取BGRA帧
// ReadRoi恒返回整帧，roiId仅作标签，子矩形裁切由OCR侧的ROI参数完成，采集层不做
public sealed class WgcCaptureBackend : ICaptureBackend, IDisposable
{
    private readonly IntPtr _session;
    private byte[] _buffer = new byte[1920 * 1080 * 4];
    private bool _disposed;

    public WgcCaptureBackend(IntPtr hwnd)
    {
        Id = "wgc_capture";
        try
        {
            _session = WgcNative.wgc_create(hwnd);
        }
        catch (DllNotFoundException)
        {
            _session = IntPtr.Zero;
        }
        Available = _session != IntPtr.Zero;
    }

    public string Id { get; }

    public bool Available { get; }

    // 专线投递帧计数（用于测实际FPS）
    public ulong DeliveredFrames => _session != IntPtr.Zero ? WgcNative.wgc_frame_count(_session) : 0;

    // 交给会话版OCR/哨兵直接读native帧仓
    public IntPtr Session => _session;

    // 热路径每tick用它做pct->px换算
    public bool TryGetMeta(out int width, out int height, out int stride, out ulong timestampMs)
    {
        width = height = stride = 0;
        timestampMs = 0;
        if (!Available || _disposed) { return false; }
        return WgcNative.wgc_frame_meta(_session, out width, out height, out stride, out timestampMs) == 1;
    }

    public RoiFrame ReadRoi(string roiId, long tick)
    {
        if (!Available || _disposed)
        {
            return new RoiFrame(roiId, tick, ReadOnlyMemory<byte>.Empty, 0, 0, 0);
        }

        int written = ReadInto(ref _buffer, out int w, out int h, out int stride, out ulong ts);
        if (written < 0)
        {
            _buffer = new byte[-written];
            written = ReadInto(ref _buffer, out w, out h, out stride, out ts);
        }

        if (written <= 0)
        {
            return new RoiFrame(roiId, tick, ReadOnlyMemory<byte>.Empty, 0, 0, 0);
        }

        byte[] copy = new byte[written];
        Buffer.BlockCopy(_buffer, 0, copy, 0, written);
        return new RoiFrame(roiId, tick, copy, w, h, stride);
    }

    private unsafe int ReadInto(ref byte[] buf, out int w, out int h, out int stride, out ulong ts)
    {
        w = h = stride = 0;
        ts = 0;
        int cap = buf.Length;
        int written;
        lock (buf)
        {
            fixed (byte* p = buf)
            {
                written = WgcNative.wgc_read_bgra(
                    _session, (IntPtr)p, cap, out w, out h, out stride, out ts);
            }
        }
        return written;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_session != IntPtr.Zero)
        {
            WgcNative.wgc_release(_session);
        }
    }
}
