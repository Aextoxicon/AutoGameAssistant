using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AutoGameAssistant.Core.Runtime;

// 按标题子串定位可见窗口(hwnd)
internal static class WindowFinder
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32", SetLastError = true)]
    private static extern int EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    [DllImport("user32")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    private const byte VkMenu = 0x12;
    private const uint KeyEventKeyUp = 2;

    // 最小化的先还原，前台锁拦截时附到当前前台线程，再激活并确认真实切换
    public static bool TryActivate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) { return false; }
        if (IsIconic(hwnd)) { ShowWindow(hwnd, 9); }
        if (GetForegroundWindow() == hwnd) { return true; }

        uint currentThread = GetCurrentThreadId();
        for (int attempt = 0; attempt < 3 && GetForegroundWindow() != hwnd; attempt++)
        {
            IntPtr foreground = GetForegroundWindow();
            uint foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
            bool attached = foregroundThread != 0 && foregroundThread != currentThread
                && AttachThreadInput(currentThread, foregroundThread, true);
            try
            {
                keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
                SwitchToThisWindow(hwnd, true);
                SetForegroundWindow(hwnd);
                BringWindowToTop(hwnd);
                keybd_event(VkMenu, 0, KeyEventKeyUp, UIntPtr.Zero);
            }
            finally
            {
                if (attached) { AttachThreadInput(currentThread, foregroundThread, false); }
            }
            Thread.Sleep(100);
        }
        return GetForegroundWindow() == hwnd;
    }

    public static IntPtr FindByTitleSubstring(string substr)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindowsProc callback = (hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            var sb = new StringBuilder(256);
            GetWindowText(hWnd, sb, sb.Capacity);
            if (sb.ToString().Contains(substr, StringComparison.OrdinalIgnoreCase))
            {
                found = hWnd;
                return false;
            }
            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        return found;
    }

    // 枚举可见且有标题的顶层窗口，宽高均为零的宿主跳过
    public static IReadOnlyList<(IntPtr Hwnd, string Title)> ListVisible()
    {
        var list = new List<(IntPtr, string)>();
        EnumWindowsProc callback = (hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            var sb = new StringBuilder(256);
            GetWindowText(hWnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (title.Length == 0)
            {
                return true;
            }
            if (GetWindowRect(hWnd, out Rect r) && (r.Right - r.Left) <= 0 && (r.Bottom - r.Top) <= 0)
            {
                return true;
            }

            list.Add((hWnd, title));
            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        return list;
    }
}
