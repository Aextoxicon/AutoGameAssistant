using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core.Exec.Input;

// F12注册为系统级热键,后台线程跑消息循环,触发后单向置位
internal sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const uint PmRemove = 0x0001;
    private const int HotkeyId = 1;
    private const int VkF12 = 0x7B;

    private readonly ManualResetEventSlim _registered = new(false);
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;
    private volatile bool _triggered;
    private bool _disposed;

    public bool Triggered => _triggered;
    public bool Registered { get; private set; }

    public GlobalHotkey()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "aga-hotkey" };
        _thread.Start();
        _registered.Wait(TimeSpan.FromSeconds(2));
    }

    private void Loop()
    {
        if (!RegisterHotKey(IntPtr.Zero, HotkeyId, ModNoRepeat, VkF12))
        {
            _registered.Set();
            return;
        }
        Registered = true;
        _registered.Set();
        try
        {
            while (!_stop.IsSet)
            {
                if (PeekMessage(out MSG msg, IntPtr.Zero, 0, 0, PmRemove))
                {
                    if (msg.Message == WmHotkey && msg.WParam.ToInt32() == HotkeyId)
                    {
                        _triggered = true;
                    }
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
                else
                {
                    _stop.Wait(50);
                }
            }
        }
        finally
        {
            UnregisterHotKey(IntPtr.Zero, HotkeyId);
        }
    }

    public void Dispose()
    {
        if (_disposed) { return; }
        _disposed = true;
        _stop.Set();
        _thread.Join(TimeSpan.FromSeconds(2));
        _registered.Dispose();
        _stop.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr HWnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, int vk);

    [DllImport("user32", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32", SetLastError = true)]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint min, uint max, uint removeMsg);

    [DllImport("user32")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);
}
