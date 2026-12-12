using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using System.Globalization;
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

    // 拖动写成Drag:dx,dy，dx/dy为归一化位移，终点由起点pct叠加得到
    public static bool TryParseDrag(string key, out double dx, out double dy)
    {
        dx = 0;
        dy = 0;
        if (string.IsNullOrWhiteSpace(key)) { return false; }
        string trimmed = key.Trim();
        if (!trimmed.StartsWith("Drag:", StringComparison.OrdinalIgnoreCase)) { return false; }

        string[] parts = trimmed[5..].Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 2) { return false; }
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out dx)) { return false; }
        return double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out dy);
    }

    // 拖动写成Drag:x1,y1,x2,y2，两端都是客户区pct，翻页等固定起终点动作直接用
    public static bool TryParseDragAt(string key,
        out double x1, out double y1, out double x2, out double y2)
    {
        x1 = 0;
        y1 = 0;
        x2 = 0;
        y2 = 0;
        if (string.IsNullOrWhiteSpace(key)) { return false; }
        string trimmed = key.Trim();
        if (!trimmed.StartsWith("Drag:", StringComparison.OrdinalIgnoreCase)) { return false; }

        string[] parts = trimmed[5..].Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4) { return false; }
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x1)) { return false; }
        if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y1)) { return false; }
        if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x2)) { return false; }
        return double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out y2);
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

    // 鼠标中键单击，游戏里常用于视野回正，默认不支持
    bool SendMiddleClick() => false;

    // 鼠标相对移动，dx/dy为像素增量，默认不支持
    bool SendMouseMove(int dx, int dy) => false;

    // 按住左键从A拖到B，ms为总时长，默认不支持
    bool SendDrag(int x1, int y1, int x2, int y2, int ms) => false;

    // Windows触屏注入:屏幕绝对坐标连续点击times次，默认不支持
    bool SendTouchTap(int screenX, int screenY, int times) => false;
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

        _keyMap.TryGetValue(action.Verb, out string? key);

        // 固定坐标拖动两端都写死，翻页不依赖点击锚点
        if (key is not null
            && KeyNames.TryParseDragAt(key, out double fx1, out double fy1, out double fx2, out double fy2))
        {
            if (!_probe.TryClientPoint(_target, fx1, fy1, out int sx, out int sy)
                || !_probe.TryClientPoint(_target, fx2, fy2, out int ex, out int ey))
            {
                return Refuse(FailureCodes.ClickOutOfClient);
            }

            if (!_injector.SendDrag(sx, sy, ex, ey, Math.Max(1, action.HoldMs)))
            {
                return Refuse(FailureCodes.InputNoAck);
            }

            LastRefusal = "";
            return true;
        }

        // 拖动写成Drag:dx,dy，起点沿用点击锚点，终点由位移叠加
        if (key is not null && KeyNames.TryParseDrag(key, out double ddx, out double ddy))
        {
            if (!action.IsClick) { return Refuse(FailureCodes.ClickTargetAbsent); }
            if (!_probe.TryClientPoint(_target, action.ClickX!.Value, action.ClickY!.Value, out int sx, out int sy)
                || !_probe.TryClientPoint(_target, action.ClickX.Value + ddx, action.ClickY.Value + ddy,
                    out int ex, out int ey))
            {
                return Refuse(FailureCodes.ClickOutOfClient);
            }

            if (!_injector.SendDrag(sx, sy, ex, ey, Math.Max(1, action.HoldMs)))
            {
                return Refuse(FailureCodes.InputNoAck);
            }

            LastRefusal = "";
            return true;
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

        if (key is null)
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
            if (dx == 0 && dy == 0) { return Refuse(FailureCodes.ServoUnavailable); }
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

    private readonly IFocusProbe _probe;
    private readonly Func<bool>? _emergencyCheck;
    private bool _disarmed;

    public Win32KeyInjector(IFocusProbe? probe = null, Func<bool>? emergencyCheck = null)
    {
        _probe = probe ?? new Win32FocusProbe();
        _emergencyCheck = emergencyCheck;
    }

    // 输入边界统一检查F12,按下后单向拒绝后续输入,恢复要重开进程
    private bool Ready()
    {
        if (_disarmed) { return false; }
        if ((_emergencyCheck?.Invoke() ?? false) || _probe.IsHeld(SendInputActionSink.EmergencyStopKey))
        {
            _disarmed = true;
            if (Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1")
            {
                Console.WriteLine("EMERGENCY F12 held, input disarmed");
            }
            return false;
        }
        return true;
    }

    public bool Send(int vk, int holdMs, int burst)
    {
        if (!Ready()) { return false; }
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
    private const uint MouseEventMiddleDown = 0x0020;
    private const uint MouseEventMiddleUp = 0x0040;
    private const uint MouseEventAbsolute = 0x8000;
    private const uint MouseEventVirtualDesk = 0x4000;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    // 绝对坐标按虚拟桌面换算，多显示器下只算主屏会点偏
    public bool SendClick(int screenX, int screenY)
    {
        if (!Ready()) { return false; }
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

    // 绝对坐标拖动，先移到A再按下，分步移到B后松开，让游戏识别为拖拽而非点击
    public bool SendDrag(int x1, int y1, int x2, int y2, int ms)
    {
        if (!Ready()) { return false; }
        int left = GetSystemMetrics(SmXVirtualScreen);
        int top = GetSystemMetrics(SmYVirtualScreen);
        int width = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        int height = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));

        int ax = (int)((x1 - left) * 65535L / width);
        int ay = (int)((y1 - top) * 65535L / height);
        int bx = (int)((x2 - left) * 65535L / width);
        int by = (int)((y2 - top) * 65535L / height);
        uint moveFlags = MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk;

        if (!SendMouseAbsolute(ax, ay, moveFlags) || !SendMouseButton(MouseEventLeftDown)) { return false; }

        int steps = DragSteps(x1, y1, x2, y2);
        int delay = Math.Max(1, ms / steps);
        bool ok = true;
        try
        {
            for (int i = 1; i <= steps; i++)
            {
                Thread.Sleep(delay);
                int nx = ax + (int)((long)(bx - ax) * i / steps);
                int ny = ay + (int)((long)(by - ay) * i / steps);
                if (!SendMouseAbsolute(nx, ny, moveFlags)) { ok = false; break; }
            }
        }
        finally
        {
            // 中途失败也要松开，避免左键卡在按下态
            SendMouseButton(MouseEventLeftUp);
        }

        return ok;
    }

    // 步数按距离取，短拖动也有足够采样点，长拖动不至于发几百个事件
    internal static int DragSteps(int x1, int y1, int x2, int y2)
    {
        int dist = Math.Max(Math.Abs(x2 - x1), Math.Abs(y2 - y1));
        return Math.Clamp(dist / 40, 4, 32);
    }

    private static bool SendMouseAbsolute(int nx, int ny, uint flags)
    {
        var inputs = new Input[1];
        inputs[0].Type = InputMouse;
        inputs[0].Union.Mouse = new MouseInput { Dx = nx, Dy = ny, Flags = flags };
        return SendInput(1, inputs, Marshal.SizeOf<Input>()) == 1;
    }

    private static bool SendMouseButton(uint flags)
    {
        var inputs = new Input[1];
        inputs[0].Type = InputMouse;
        inputs[0].Union.Mouse = new MouseInput { Flags = flags };
        return SendInput(1, inputs, Marshal.SizeOf<Input>()) == 1;
    }

    public bool SendMiddleClick() =>
        Ready() && SendMouseButton(MouseEventMiddleDown) && SleepThenMiddleUp();

    private static bool SleepThenMiddleUp()
    {
        Thread.Sleep(50);
        return SendMouseButton(MouseEventMiddleUp);
    }

    // 先按下再逆序松开，两次SendInput之间保持holdMs
    public bool SendHeld(int[] vks, int holdMs) =>
        Ready() && HoldKeys(vks, holdMs, phase => SendHeldPhase(vks, phase), Thread.Sleep);

    // 拆成两拍是为了让保持时间落在按下与松开之间，提交后等待不改变实际按键时长
    internal static bool HoldKeys(int[] vks, int holdMs, Func<int, bool> sendPhase, Action<int> sleep)
    {
        if (vks.Length == 0) { return false; }
        if (!sendPhase(0)) { return false; }
        sleep(Math.Max(1, holdMs));
        return sendPhase(1);
    }

    private bool SendHeldPhase(int[] vks, int phase)
    {
        var inputs = new Input[vks.Length];
        for (int i = 0; i < vks.Length; i++)
        {
            int index = phase == 0 ? i : vks.Length - 1 - i;
            ushort scan = (ushort)MapVirtualKeyW((uint)vks[i], 0);
            uint extra = IsExtended(vks[i]) ? KeyEventExtended : 0;
            inputs[index].Type = InputKeyboard;
            inputs[index].Union.Keyboard = new KeybdInput
            {
                VirtualKey = (ushort)vks[i], ScanCode = scan,
                Flags = phase == 0 ? extra : extra | KeyEventKeyUp
            };
        }

        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    // 相对位移，dx/dy为像素增量，不归一化到虚拟桌面
    public bool SendMouseMove(int dx, int dy)
    {
        if (!Ready()) { return false; }
        var inputs = new Input[1];
        inputs[0].Type = InputMouse;
        inputs[0].Union.Mouse = new MouseInput { Dx = dx, Dy = dy, Flags = MouseEventMove };
        return SendInput(1, inputs, Marshal.SizeOf<Input>()) == 1;
    }

    // mouseData按DWORD传出，负值按位转成无符号保留补码，SendInput内部按有符号解释
    public bool SendScroll(int delta, int times)
    {
        if (!Ready()) { return false; }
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

    // 触屏注入:屏幕绝对坐标,down/up成对,两次点击间留间隔
    private const uint PointerTypeTouch = 2;
    private const uint PointerFlagHover = 0x00020002; // UPDATE | INRANGE
    private const uint PointerFlagDown = 0x00010006; // DOWN | INRANGE | INCONTACT
    private const uint PointerFlagUp = 0x00040000;
    private const uint TouchFeedbackDefault = 1;
    private const uint TouchMaskContactArea = 0x00000001;

    private static bool _touchReady;

    public bool SendTouchTap(int screenX, int screenY, int times)
    {
        if (!Ready()) { return false; }
        if (!_touchReady)
        {
            if (!InitializeTouchInjection(1, TouchFeedbackDefault))
            {
                if (Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1")
                {
                    Console.WriteLine($"TOUCH init failed err={GetLastError()}");
                }
                return false;
            }
            _touchReady = true;
            if (Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1")
            {
                Console.WriteLine($"TOUCH digitizer=0x{GetSystemMetrics(94):X} maxtouch={GetSystemMetrics(95)} struct={Marshal.SizeOf<PointerTouchInfo>()} xy={screenX},{screenY}");
            }
        }

        if (!SendTouchContact(screenX, screenY, PointerFlagHover)) { return false; }
        for (int i = 0; i < Math.Max(1, times); i++)
        {
            if (i > 0) { Thread.Sleep(80); }
            if (!SendTouchContact(screenX, screenY, PointerFlagDown)) { return false; }
            Thread.Sleep(40);
            if (!SendTouchContact(screenX, screenY, PointerFlagUp)) { return false; }
        }

        return true;
    }

    private static uint _touchFrameId;

    private static bool SendTouchContact(int x, int y, uint flags)
    {
        var pt = new TouchPoint { X = x, Y = y };
        var rect = new TouchRect { Left = x - 5, Top = y - 5, Right = x + 5, Bottom = y + 5 };
        var info = new PointerTouchInfo
        {
            Pointer = new PointerInfo
            {
                PointerType = PointerTypeTouch,
                PointerId = 1,
                FrameId = ++_touchFrameId,
                PointerFlags = flags,
                PixelLocation = pt,
                PixelLocationRaw = pt,
                HistoryCount = 1
            },
            TouchMask = TouchMaskContactArea,
            Contact = rect,
            ContactRaw = rect,
            Pressure = 512
        };
        if (!InjectTouchInput(1, ref info))
        {
            if (Environment.GetEnvironmentVariable("AGA_TURN_TRACE") == "1")
            {
                Console.WriteLine($"TOUCH inject failed err={GetLastError()} flags=0x{flags:X}");
            }
            return false;
        }
        return true;
    }

    [DllImport("user32", SetLastError = true)]
    private static extern bool InitializeTouchInjection(uint maxCount, uint feedbackMode);

    [DllImport("user32", SetLastError = true)]
    private static extern bool InjectTouchInput(uint count, ref PointerTouchInfo contacts);

    [DllImport("kernel32")]
    private static extern uint GetLastError();

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint PointerType;
        public uint PointerId;
        public uint FrameId;
        public uint PointerFlags;
        public IntPtr SourceDevice;
        public IntPtr WindowTarget;
        public TouchPoint PixelLocation;
        public TouchPoint HimetricLocation;
        public TouchPoint PixelLocationRaw;
        public TouchPoint HimetricLocationRaw;
        public uint Time;
        public uint HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerTouchInfo
    {
        public PointerInfo Pointer;
        public uint TouchFlags;
        public uint TouchMask;
        public TouchRect Contact;
        public TouchRect ContactRaw;
        public uint Orientation;
        public uint Pressure;
    }

    private bool SendOne(int vk, int holdMs) => SendHeld([vk], holdMs);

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
