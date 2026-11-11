using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Ocr;

// 从native会话帧仓直接裁ROI识别
// 与RealOcrSource共用JSON解析，只是像素来源不同，离线诊断/synthetic帧仍走RealOcrSource
public sealed class SessionOcrSource : IOcrSource
{
    private const int InitialCap = 64 * 1024;
    private static readonly bool NativeReady = Probe();

    private readonly IntPtr _session;

    public SessionOcrSource(IntPtr session)
    {
        _session = session;
    }

    public string Id => "win_media_ocr";

    public bool Available => NativeReady && _session != IntPtr.Zero;

    public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec) =>
        ToLines(frame.RoiId, ReadBoxes(spec));

    public IReadOnlyList<OcrBox> ReadBoxes(OcrReadSpec spec)
    {
        if (!Available) { return []; }
        byte[] json = Recognize(spec);
        return json.Length == 0 ? [] : RealOcrSource.Parse(json);
    }

    private static bool Probe()
    {
        if (!NativeLibrary.TryLoad(WgcNative.Dll, out IntPtr handle)) { return false; }
        try { return NativeLibrary.TryGetExport(handle, "wgc_ocr_session", out _); }
        finally { NativeLibrary.Free(handle); }
    }

    private static IReadOnlyList<OcrLine> ToLines(string roiId, IReadOnlyList<OcrBox> boxes) =>
        RealOcrSource.ToLines(roiId, boxes);

    private unsafe byte[] Recognize(OcrReadSpec spec)
    {
        byte[] langBytes = string.IsNullOrEmpty(spec.Lang)
            ? []
            : Encoding.UTF8.GetBytes(spec.Lang + "\0");
        byte[] buf = new byte[InitialCap];
        int written;
        fixed (byte* pLang = langBytes)
        fixed (byte* pOut = buf)
        {
            written = WgcNative.wgc_ocr_session(
                _session, spec.X, spec.Y, spec.W, spec.H, pLang, pOut, buf.Length);
        }

        if (written < 0)
        {
            buf = new byte[-written];
            fixed (byte* pLang = langBytes)
            fixed (byte* pOut = buf)
            {
                written = WgcNative.wgc_ocr_session(
                    _session, spec.X, spec.Y, spec.W, spec.H, pLang, pOut, buf.Length);
            }
        }

        if (written <= 0) { return []; }
        Array.Resize(ref buf, written);
        return buf;
    }
}
