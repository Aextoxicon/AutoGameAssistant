using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core.Exec.Capture;

// 显示一张BMP，鼠标点一下返回原图坐标，ESC或关窗返回null
public static class PointPicker
{
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WmPaint = 0x000F;
    private const uint WmDestroy = 0x0002;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmKeyDown = 0x0100;
    private const int VkEscape = 0x1B;
    private const uint CsHRedraw = 0x0002;
    private const uint CsVRedraw = 0x0001;
    private const int IdcArrow = 32512;
    private const int ColorWindow = 5;
    private const uint BiRgb = 0;
    private const uint Srccopy = 0x00CC0020;
    private const int SmCxScreen = 0;

    private static RoiFrame? _frame;
    private static double _scale = 1;
    private static int _clientW;
    private static int _clientH;
    private static int _pickedX = -1;
    private static int _pickedY = -1;
    private static IntPtr _hwnd;

    // 返回原图坐标，用户取消返回null
    public static (int X, int Y)? Show(RoiFrame frame, int maxWidth = 1200, int maxHeight = 800)
    {
        SetProcessDPIAware();

        int screenW = GetSystemMetrics(SmCxScreen);
        if (screenW > 0 && maxWidth > screenW) { maxWidth = screenW - 80; }

        _frame = frame;
        _scale = Math.Min(1.0, Math.Min(
            (double)maxWidth / frame.Width, (double)maxHeight / frame.Height));
        _clientW = Math.Max(1, (int)(frame.Width * _scale));
        _clientH = Math.Max(1, (int)(frame.Height * _scale));
        _pickedX = -1;
        _pickedY = -1;

        IntPtr instance = GetModuleHandle(null);
        string className = "AgaPointPicker";
        string title = $"点一下要采样的位置（{frame.Width}×{frame.Height}）· ESC取消";

        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            style = CsHRedraw | CsVRedraw,
            // NativeAOT不支持GetFunctionPointerForDelegate，只能取UnmanagedCallersOnly的函数指针
            lpfnWndProc = WndProcPointer(),
            hInstance = instance,
            hCursor = LoadCursor(IntPtr.Zero, (IntPtr)IdcArrow),
            hbrBackground = (IntPtr)(ColorWindow + 1),
            lpszClassName = className
        };

        if (RegisterClassExW(ref wc) == 0) { return null; }

        var rect = new Rect { Left = 0, Top = 0, Right = _clientW, Bottom = _clientH };
        AdjustWindowRect(ref rect, WsOverlappedWindow, false);

        _hwnd = CreateWindowExW(
            0, className, title, WsOverlappedWindow,
            40, 40, rect.Right - rect.Left, rect.Bottom - rect.Top,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero) { return null; }

        ShowWindow(_hwnd, 5);
        UpdateWindow(_hwnd);

        while (GetMessageW(out Msg msg, IntPtr.Zero, 0, 0))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        return _pickedX >= 0 ? (_pickedX, _pickedY) : null;
    }

    private static unsafe IntPtr WndProcPointer() =>
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, IntPtr>)&WndProc;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmPaint:
                Paint(hWnd);
                return IntPtr.Zero;

            case WmLButtonDown:
                int x = (short)(lParam.ToInt64() & 0xFFFF);
                int y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                StoreOriginal(x, y);
                DestroyWindow(hWnd);
                return IntPtr.Zero;

            case WmKeyDown:
                if ((int)wParam == VkEscape) { DestroyWindow(hWnd); }
                return IntPtr.Zero;

            case WmDestroy:
                PostQuitMessage(0);
                return IntPtr.Zero;

            default:
                return DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    // 点到的客户区坐标要除回去才是原图像素
    private static void StoreOriginal(int clientX, int clientY)
    {
        if (_frame is not { } frame || _scale <= 0) { return; }

        int x = (int)Math.Round(clientX / _scale);
        int y = (int)Math.Round(clientY / _scale);
        _pickedX = Math.Clamp(x, 0, frame.Width - 1);
        _pickedY = Math.Clamp(y, 0, frame.Height - 1);
    }

    private static void Paint(IntPtr hWnd)
    {
        IntPtr dc = BeginPaint(hWnd, out PaintStruct ps);
        if (_frame is { } frame && !frame.Bgra.IsEmpty)
        {
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = 40,
                    Width = frame.Width,
                    // 负高度表示自上而下，与RoiFrame的行序一致
                    Height = -frame.Height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BiRgb
                }
            };

            IntPtr bits = Marshal.AllocHGlobal(frame.Bgra.Length);
            try
            {
                unsafe
                {
                    fixed (byte* src = frame.Bgra.Span)
                    {
                        Buffer.MemoryCopy(src, (void*)bits, frame.Bgra.Length, frame.Bgra.Length);
                    }
                }

                StretchDIBits(dc, 0, 0, _clientW, _clientH, 0, 0, frame.Width, frame.Height,
                    bits, ref info, 0, Srccopy);
            }
            finally
            {
                Marshal.FreeHGlobal(bits);
            }
        }

        EndPaint(hWnd, ref ps);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint privateData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr hdc;
        public int fErase;
        public Rect rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32")]
    private static extern bool SetProcessDPIAware();

    [DllImport("user32")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx wc);

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32")]
    private static extern bool AdjustWindowRect(ref Rect rect, uint style, bool menu);

    [DllImport("user32")]
    private static extern bool ShowWindow(IntPtr hWnd, int cmd);

    [DllImport("user32")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32")]
    private static extern bool GetMessageW(out Msg msg, IntPtr hWnd, uint min, uint max);

    [DllImport("user32")]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32")]
    private static extern IntPtr DispatchMessageW(ref Msg msg);

    [DllImport("user32")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32")]
    private static extern void PostQuitMessage(int code);

    [DllImport("user32")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PaintStruct ps);

    [DllImport("user32")]
    private static extern bool EndPaint(IntPtr hWnd, ref PaintStruct ps);

    [DllImport("user32")]
    private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);

    [DllImport("gdi32")]
    private static extern int StretchDIBits(
        IntPtr hdc, int xDest, int yDest, int wDest, int hDest,
        int xSrc, int ySrc, int wSrc, int hSrc,
        IntPtr bits, ref BitmapInfo info, uint usage, uint rop);
}
