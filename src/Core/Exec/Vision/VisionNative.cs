using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core.Exec.Vision;

// OCV的HSV刻度:H取0~179，S与V取0~255
public sealed record HsvBand(
    double HMin, double HMax,
    double SMin, double SMax,
    double VMin, double VMax)
{
    public static HsvBand Cream => new(15, 35, 60, 160, 220, 255);
    public static HsvBand Cyan => new(80, 105, 90, 255, 140, 255);
    public static HsvBand Marker => new(85, 100, 40, 150, 190, 255);
}

// native aga_vision 返回值语义:负数=错误,0=未找到,正数=成功(components 的正数为组件数)
internal static class AgaVisionStatus
{
    public const int Error = -1;
    public const int InvalidArgument = -2;
    public const int InvalidImage = -3;
    public const int Success = 1;
    public const int NotFound = 0;

    public static bool IsSuccess(int status) => status > 0;
    public static bool IsError(int status) => status < 0;
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct NativeComponent
{
    public readonly double Cx;
    public readonly double Cy;
    public readonly int Area;
    public readonly int MinX;
    public readonly int MinY;
    public readonly int MaxX;
    public readonly int MaxY;
}

internal static class VisionNative
{
    private const string Dll = "aga_vision";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int aga_vision_components(
        byte* bgra, int w, int h, int stride,
        int roiX, int roiY, int roiW, int roiH,
        double hMin, double hMax, double sMin, double sMax, double vMin, double vMax,
        int minArea, int maxOut, NativeComponent* outComponents);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int aga_vision_match(
        byte* bgra, int w, int h, int stride,
        byte* templGray, int tw, int th,
        int roiX, int roiY, int roiW, int roiH,
        double minScore, double* outCx, double* outCy, double* outScore);

    internal static unsafe bool Match(
        ReadOnlyMemory<byte> bgra, int width, int height, int stride,
        ReadOnlySpan<byte> templGray, int tw, int th,
        int roiX, int roiY, int roiW, int roiH, double minScore,
        out double cx, out double cy, out double score)
    {
        cx = cy = score = 0;
        if (bgra.IsEmpty || templGray.Length < tw * th) { return false; }
        fixed (byte* bptr = bgra.Span)
        fixed (byte* tptr = templGray)
        {
            double x = 0, y = 0, s = 0;
            int status = aga_vision_match(bptr, width, height, stride, tptr, tw, th,
                roiX, roiY, roiW, roiH, minScore, &x, &y, &s);
            cx = x; cy = y; score = s;
            return AgaVisionStatus.IsSuccess(status);
        }
    }

    internal static unsafe IReadOnlyList<NativeComponent> Components(
        ReadOnlyMemory<byte> bgra, int width, int height, int stride,
        int roiX, int roiY, int roiW, int roiH,
        HsvBand band, int minArea, int maxOut)
    {
        if (bgra.IsEmpty || width <= 0 || height <= 0) { return Array.Empty<NativeComponent>(); }
        fixed (byte* ptr = bgra.Span)
        {
            NativeComponent* buf = stackalloc NativeComponent[maxOut];
            int n = aga_vision_components(ptr, width, height, stride, roiX, roiY, roiW, roiH,
                band.HMin, band.HMax, band.SMin, band.SMax, band.VMin, band.VMax,
                minArea, maxOut, buf);
            // n>0=找到的数量;n==0=NOT_FOUND;n<0=错误码,两者都按空结果处理
            if (n <= 0) { return Array.Empty<NativeComponent>(); }
            var result = new NativeComponent[n];
            for (int i = 0; i < n; i++) { result[i] = buf[i]; }
            return result;
        }
    }
}
