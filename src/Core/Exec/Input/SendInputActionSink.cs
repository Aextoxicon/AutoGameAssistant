using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core.Exec.Input;

// 复合映射要方向参数，第一期只做单键
public static class KeyNames
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
        ["Enter"] = 0x0D,
        ["Return"] = 0x0D,
        ["Tab"] = 0x09,
        ["Space"] = 0x20,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Shift"] = 0x10,
        ["Ctrl"] = 0x11,
        ["Control"] = 0x11,
        ["Alt"] = 0x12,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["F12"] = 0x7B
    };

    // 滚轮一格的标准位移，SendInput的mouseData以此为单位
    public const int WheelDelta = 120;

    // 滚轮不是虚拟键码，单独解析成带符号的一格位移
    public static bool TryParseWheel(string key, out int delta)
    {
        delta = 0;
        if (string.IsNullOrWhiteSpace(key)) { return false; }
        string trimmed = key.Trim();
        if (trimmed.Equals("WheelUp", StringComparison.OrdinalIgnoreCase))
        {
            delta = WheelDelta;
            return true;
        }
        if (trimmed.Equals("WheelDown", StringComparison.OrdinalIgnoreCase))
        {
            delta = -WheelDelta;
            return true;
        }
        return false;
    }

    public static bool TryParse(string key, out int vk)
    {
        vk = 0;
        if (string.IsNullOrWhiteSpace(key)) { return false; }

        string trimmed = key.Trim();
        if (Named.TryGetValue(trimmed, out vk)) { return true; }
        if (trimmed.Length != 1) { return false; }

        char c = char.ToUpperInvariant(trimmed[0]);
        if (c is >= 'A' and <= 'Z') { vk = c; return true; }
        if (c is >= '0' and <= '9') { vk = c; return true; }
        return false;
    }

    // 组合键写成W+D或Ctrl+R，段间用+分隔，任一段解析失败整组拒绝
    public static bool TryParseCombo(string key, out int[] vks)
    {
        vks = [];
        if (string.IsNullOrWhiteSpace(key)) { return false; }

        string[] parts = key.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) { return false; }

        int[] parsed = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!TryParse(parts[i], out parsed[i])) { return false; }
        }

        vks = parsed;
        return true;
    }
}

// 测试换假实现，不碰本机键盘
public interface IKeyInjector
{
    bool Available { get; }
    bool Send(int vk, int holdMs, int burst);

    // 屏幕绝对坐标单击，默认不支持，测试可覆盖
    bool SendClick(int screenX, int screenY) => false;

    // delta为带符号的WHEEL_DELTA整数倍，times为连续滚几格
    bool SendScroll(int delta, int times) => false;

    // 多键同时按住holdMs后逆序松开，默认不支持
    bool SendHeld(int[] vks, int holdMs) => false;

    // 鼠标相对移动，dx/dy为像素增量，默认不支持
    bool SendMouseMove(int dx, int dy) => false;
}

public interface IFocusProbe
{
    bool IsAlive(IntPtr target);
    bool IsForeground(IntPtr target);
    bool IsHeld(int vk);

    // 客户区归一化坐标转屏幕坐标，默认不支持
    bool TryClientPoint(IntPtr target, double pctX, double pctY, out int screenX, out int screenY)
    {
        screenX = 0;
        screenY = 0;
        return false;
    }
}

// 前置不过就不发，往非前台窗口发键是纯副作用
public sealed class SendInputActionSink : IActionSink
{
    // 不在默认key_map里，冲突概率低
    public const int EmergencyStopKey = 0x7B;

    private readonly IntPtr _target;
    private readonly IReadOnlyDictionary<string, string> _keyMap;
    private readonly IKeyInjector _injector;
    private readonly IFocusProbe _probe;
    private bool _disarmed;

    public SendInputActionSink(
        IntPtr target,
        IReadOnlyDictionary<string, string> keyMap,
        IKeyInjector? injector = null,
        IFocusProbe? probe = null)
    {
        _target = target;
        _keyMap = keyMap;
        _injector = injector ?? new Win32KeyInjector();
        _probe = probe ?? new Win32FocusProbe();
    }

    public string Id => "send_input";
    public bool Available => _injector.Available;

    public string LastRefusal { get; private set; } = "";

    // 单向锁，恢复要重开进程重新--arm
    public bool Disarmed => _disarmed;

    public bool Emit(ActionIntent action)
    {
        if (_disarmed)
        {
            return Refuse(FailureCodes.EmergencyStop);
        }

        if (_probe.IsHeld(EmergencyStopKey))
        {
            _disarmed = true;
            return Refuse(FailureCodes.EmergencyStop);
        }

        if (!_probe.IsAlive(_target))
        {
            return Refuse(FailureCodes.WindowGone);
        }

        if (!_probe.IsForeground(_target))
        {
            return Refuse(FailureCodes.NotForeground);
        }

        // 目标位置由决策层按元素框中心算好，这里只负责落到屏幕
        if (action.IsClick)
        {
            if (!_probe.TryClientPoint(
                    _target, action.ClickX!.Value, action.ClickY!.Value, out int sx, out int sy))
            {
                return Refuse(FailureCodes.ClickOutOfClient);
            }

            if (!_injector.SendClick(sx, sy))
            {
                return Refuse(FailureCodes.InputNoAck);
            }

            LastRefusal = "";
            return true;
        }

        if (!_keyMap.TryGetValue(action.Verb, out string? key))
        {
            return Refuse(FailureCodes.UnsupportedKey);
        }

        // 滚轮键不是虚拟键码，走独立注入分支
        if (KeyNames.TryParseWheel(key, out int delta))
        {
            if (!_injector.SendScroll(delta, Math.Max(1, action.Burst)))
            {
                return Refuse(FailureCodes.InputNoAck);
            }

            LastRefusal = "";
            return true;
        }

        if (key.Equals("MouseMove", StringComparison.OrdinalIgnoreCase))
        {
            int dx = (int)Math.Round(action.Dx);
            int dy = (int)Math.Round(action.Dy);
            if (!_injector.SendMouseMove(dx, dy))
            {
                return Refuse(FailureCodes.InputNoAck);
            }

            LastRefusal = "";
            return true;
        }

        if (KeyNames.TryParse(key, out int vk))
        {
            if (!_injector.Send(vk, Math.Max(0, action.HoldMs), Math.Max(1, action.Burst)))
            {
                return Refuse(FailureCodes.InputNoAck);
            }

            LastRefusal = "";
            return true;
        }

        // 组合键写成W+D，逐段解析成虚拟键码后同时按住
        if (KeyNames.TryParseCombo(key, out int[]? vks))
        {
            if (!_injector.SendHeld(vks, Math.Max(0, action.HoldMs)))
            {
                return Refuse(FailureCodes.InputNoAck);
            }

            LastRefusal = "";
            return true;
        }

        return Refuse(FailureCodes.UnsupportedKey);
    }

    private bool Refuse(string reason)
    {
        LastRefusal = reason;
        return false;
    }
}

// 真发出了才记，否则回放会当成动作成功
public sealed class ArmActionSink : IActionSink
{
    private readonly IActionSink _live;
    private readonly RecordingActionSink _recorder;

    public ArmActionSink(IActionSink live, RecordingActionSink recorder)
    {
        _live = live;
        _recorder = recorder;
    }

    public string Id => "arm";
    public bool Available => _live.Available;
    public string LastRefusal => _live.LastRefusal;

    public bool Emit(ActionIntent action)
    {
        if (!_live.Emit(action)) { return false; }
        _recorder.Emit(action);
        return true;
    }
}

internal sealed class Win32KeyInjector : IKeyInjector
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventExtended = 0x0001;

    public bool Available => OperatingSystem.IsWindows();

    public bool Send(int vk, int holdMs, int burst)
    {
        for (int i = 0; i < burst; i++)
        {
            if (i > 0) { Thread.Sleep(30); }
            if (!SendOne(vk, holdMs)) { return false; }
        }

        return true;
    }

    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventWheel = 0x0800;
    private const uint MouseEventAbsolute = 0x8000;
    private const uint MouseEventVirtualDesk = 0x4000;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    // 绝对坐标按虚拟桌面换算，多显示器下只算主屏会点偏
    public bool SendClick(int screenX, int screenY)
    {
        int left = GetSystemMetrics(SmXVirtualScreen);
        int top = GetSystemMetrics(SmYVirtualScreen);
        int width = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        int height = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));

        int nx = (int)((screenX - left) * 65535L / width);
        int ny = (int)((screenY - top) * 65535L / height);
        uint flags = MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk;

        var inputs = new Input[3];
        inputs[0].Type = InputMouse;
        inputs[0].Union.Mouse = new MouseInput { Dx = nx, Dy = ny, Flags = flags };
        inputs[1].Type = InputMouse;
        inputs[1].Union.Mouse = new MouseInput { Flags = MouseEventLeftDown };
        inputs[2].Type = InputMouse;
        inputs[2].Union.Mouse = new MouseInput { Flags = MouseEventLeftUp };

        uint written = SendInput(3, inputs, Marshal.SizeOf<Input>());
        return written == 3;
    }

    // 多键先按下后逆序松开，中间保持holdMs，用一次SendInput提交避免逐条之间的时序漂移
    public bool SendHeld(int[] vks, int holdMs)
    {
        if (vks.Length == 0) { return false; }

        var inputs = new Input[vks.Length * 2];
        for (int i = 0; i < vks.Length; i++)
        {
            ushort scan = (ushort)MapVirtualKeyW((uint)vks[i], 0);
            uint extra = IsExtended(vks[i]) ? KeyEventExtended : 0;
            inputs[i].Type = InputKeyboard;
            inputs[i].Union.Keyboard = new KeybdInput
            {
                VirtualKey = (ushort)vks[i], ScanCode = scan, Flags = extra
            };

            int up = vks.Length * 2 - 1 - i;
            inputs[up].Type = InputKeyboard;
            inputs[up].Union.Keyboard = new KeybdInput
            {
                VirtualKey = (ushort)vks[i], ScanCode = scan, Flags = extra | KeyEventKeyUp
            };
        }

        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length) { return false; }
        Thread.Sleep(Math.Max(1, holdMs));
        return true;
    }

    // 相对位移，dx/dy为像素增量，不归一化到虚拟桌面
    public bool SendMouseMove(int dx, int dy)
    {
        var inputs = new Input[1];
        inputs[0].Type = InputMouse;
        inputs[0].Union.Mouse = new MouseInput { Dx = dx, Dy = dy, Flags = MouseEventMove };
        return SendInput(1, inputs, Marshal.SizeOf<Input>()) == 1;
    }

    // mouseData按DWORD传出，负值按位转成无符号保留补码，SendInput内部按有符号解释
    public bool SendScroll(int delta, int times)
    {
        for (int i = 0; i < times; i++)
        {
            if (i > 0) { Thread.Sleep(30); }
            var inputs = new Input[1];
            inputs[0].Type = InputMouse;
            inputs[0].Union.Mouse = new MouseInput
            {
                MouseData = unchecked((uint)delta),
                Flags = MouseEventWheel
            };

            if (SendInput(1, inputs, Marshal.SizeOf<Input>()) != 1) { return false; }
        }

        return true;
    }

    private const uint InputMouse = 0;

    private static bool SendOne(int vk, int holdMs)
    {
        ushort scan = (ushort)MapVirtualKeyW((uint)vk, 0);
        uint extra = IsExtended(vk) ? KeyEventExtended : 0;
        var inputs = new Input[2];

        inputs[0].Type = InputKeyboard;
        inputs[0].Union.Keyboard = new KeybdInput { VirtualKey = (ushort)vk, ScanCode = scan, Flags = extra };
        inputs[1].Type = InputKeyboard;
        inputs[1].Union.Keyboard = new KeybdInput
        {
            VirtualKey = (ushort)vk,
            ScanCode = scan,
            Flags = extra | KeyEventKeyUp
        };

        uint written = SendInput(2, inputs, Marshal.SizeOf<Input>());
        if (written != 2) { return false; }

        Thread.Sleep(Math.Max(1, holdMs));
        return true;
    }

    // 不带扩展位会被当成小键盘数字
    private static bool IsExtended(int vk) => vk is 0x25 or 0x26 or 0x27 or 0x28 or 0x2E or 0x24 or 0x23 or 0x21 or 0x22 or 0x2D or 0x2C;

    [DllImport("user32", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    [DllImport("user32")]
    private static extern int GetSystemMetrics(int index);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    // 按最大成员MOUSEINPUT对齐，x64上整结构40字节
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeybdInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Msg;
        public ushort ParamL;
        public ushort ParamH;
    }
}

internal sealed class Win32FocusProbe : IFocusProbe
{
    public bool IsAlive(IntPtr target) => target != IntPtr.Zero && IsWindow(target);

    public bool IsForeground(IntPtr target) => GetForegroundWindow() == target;

    public bool IsHeld(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // 客户区归一化坐标->窗口左上角->屏幕坐标
    public bool TryClientPoint(IntPtr target, double pctX, double pctY, out int screenX, out int screenY)
    {
        screenX = 0;
        screenY = 0;
        if (!GetClientRect(target, out ClientRect rect)) { return false; }

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) { return false; }

        var point = new ClientPoint
        {
            X = (int)Math.Round(pctX * width),
            Y = (int)Math.Round(pctY * height)
        };

        if (!ClientToScreen(target, ref point)) { return false; }
        screenX = point.X;
        screenY = point.Y;
        return true;
    }

    [DllImport("user32")]
    private static extern bool GetClientRect(IntPtr hWnd, out ClientRect rect);

    [DllImport("user32")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref ClientPoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32")]
    private static extern short GetAsyncKeyState(int vKey);
}
