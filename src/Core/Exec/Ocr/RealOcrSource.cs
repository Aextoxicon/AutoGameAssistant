using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Ocr;

// wgc_capture.dll的wgc_ocr导出
public sealed class RealOcrSource : IOcrSource
{
    private const int InitialCap = 64 * 1024;
    private static readonly bool NativeReady = Probe();

    public string Id => "win_media_ocr";

    public bool Available => NativeReady;

    public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec) =>
        ToLines(frame.RoiId, ReadBoxes(frame, spec));

    public IReadOnlyList<OcrBox> ReadBoxes(RoiFrame frame, OcrReadSpec spec)
    {
        if (!Available || frame.Bgra.IsEmpty || frame.Width <= 0 || frame.Height <= 0) { return []; }
        byte[] json = Recognize(frame, spec);
        return json.Length == 0 ? [] : Parse(json);
    }

    private static bool Probe()
    {
        if (!NativeLibrary.TryLoad(WgcNative.Dll, out IntPtr handle)) { return false; }
        try { return NativeLibrary.TryGetExport(handle, "wgc_ocr", out _); }
        finally { NativeLibrary.Free(handle); }
    }

    internal static IReadOnlyList<OcrLine> ToLines(string roiId, IReadOnlyList<OcrBox> boxes)
    {
        var lines = new List<OcrLine>(boxes.Count);
        foreach (OcrBox box in boxes)
        {
            // Windows.Media.Ocr不返回置信度，硬填1.0让下游阈值恒不过滤
            lines.Add(new OcrLine(roiId, box.Text, 1.0, box));
        }

        return lines;
    }

    internal static IReadOnlyList<OcrBox> Parse(ReadOnlyMemory<byte> json)
    {
        var boxes = new List<OcrBox>();
        using JsonDocument doc = JsonDocument.Parse(json);
        foreach (JsonElement line in doc.RootElement.GetProperty("lines").EnumerateArray())
        {
            boxes.Add(new OcrBox(
                line.GetProperty("text").GetString() ?? string.Empty,
                line.GetProperty("x").GetDouble(),
                line.GetProperty("y").GetDouble(),
                line.GetProperty("w").GetDouble(),
                line.GetProperty("h").GetDouble()));
        }

        return boxes;
    }

    private static unsafe byte[] Recognize(RoiFrame frame, OcrReadSpec spec)
    {
        ReadOnlySpan<byte> src = frame.Bgra.Span;
        byte[] langBytes = string.IsNullOrEmpty(spec.Lang)
            ? []
            : Encoding.UTF8.GetBytes(spec.Lang + "\0");
        byte[] buf = new byte[InitialCap];
        int written;
        fixed (byte* pSrc = src)
        fixed (byte* pLang = langBytes)
        fixed (byte* pOut = buf)
        {
            written = WgcNative.wgc_ocr(
                pSrc, frame.Width, frame.Height, frame.Stride, spec.X, spec.Y, spec.W, spec.H,
                pLang, pOut, buf.Length);
        }

        if (written < 0)
        {
            buf = new byte[-written];
            fixed (byte* pSrc = src)
            fixed (byte* pLang = langBytes)
            fixed (byte* pOut = buf)
            {
                written = WgcNative.wgc_ocr(
                    pSrc, frame.Width, frame.Height, frame.Stride, spec.X, spec.Y, spec.W, spec.H,
                    pLang, pOut, buf.Length);
            }
        }

        if (written <= 0) { return []; }
        Array.Resize(ref buf, written);
        return buf;
    }
}
