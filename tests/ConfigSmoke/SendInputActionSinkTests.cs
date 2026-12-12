using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Tests;

public class SendInputActionSinkTests
{
    private static readonly IntPtr Target = 0x1234;
    private static readonly Dictionary<string, string> KeyMap = new(StringComparer.Ordinal)
    {
        ["confirm"] = "E",
        ["cancel"] = "Esc",
        ["move_vec"] = "WASD",
        ["zoom_in"] = "WheelUp",
        ["zoom_out"] = "WheelDown",
        ["diagonal"] = "W+D",
        ["look"] = "MouseMove",
        ["swipe"] = "Drag:-0.5,0"
    };

    [Fact]
    public void KeyNames_Parse()
    {
        (string Key, int Vk)[] valid =
        [
            ("E", 0x45), ("e", 0x45), ("7", 0x37), ("Esc", 0x1B),
            ("space", 0x20), (" Enter ", 0x0D)
        ];
        foreach ((string key, int vk) in valid)
        {
            Assert.True(KeyNames.TryParse(key, out int actual), key);
            Assert.Equal(vk, actual);
        }

        string[] invalid = ["WASD", "MouseMove", "", "NoSuchKey"];
        foreach (string key in invalid)
        {
            Assert.False(KeyNames.TryParse(key, out _), key);
        }
    }

    [Fact]
    public void KeyNames_ParseCombo()
    {
        (string Key, int[] Vks)[] valid =
        [
            ("W+D", [0x57, 0x44]), ("Ctrl+R", [0x11, 0x52])
        ];
        foreach ((string key, int[] vks) in valid)
        {
            Assert.True(KeyNames.TryParseCombo(key, out int[] actual), key);
            Assert.Equal(vks, actual);
        }

        string[] invalid = ["WASD", "W+NoSuchKey", "W+"];
        foreach (string key in invalid)
        {
            Assert.False(KeyNames.TryParseCombo(key, out _), key);
        }
    }

    [Fact]
    public void KeyNames_ParseWheel()
    {
        (string Key, int Delta)[] valid =
        [
            ("WheelUp", 120), ("wheelup", 120), ("WheelDown", -120), (" WHEELDOWN ", -120)
        ];
        foreach ((string key, int delta) in valid)
        {
            Assert.True(KeyNames.TryParseWheel(key, out int actual), key);
            Assert.Equal(delta, actual);
        }

        string[] invalid = ["E", "WASD", "", "Wheel"];
        foreach (string key in invalid)
        {
            Assert.False(KeyNames.TryParseWheel(key, out _), key);
        }
    }

    [Fact]
    public void KeyNames_ParseDrag()
    {
        (string Key, double Dx, double Dy)[] valid =
        [
            ("Drag:-0.5,0", -0.5, 0), (" drag:0.25,-0.75 ", 0.25, -0.75), ("Drag:0,0", 0, 0)
        ];
        foreach ((string key, double dx, double dy) in valid)
        {
            Assert.True(KeyNames.TryParseDrag(key, out double px, out double py), key);
            Assert.Equal(dx, px, 4);
            Assert.Equal(dy, py, 4);
        }

        string[] invalid = ["Drag", "Drag:1", "Drag:x,0", "MouseMove", ""];
        foreach (string key in invalid)
        {
            Assert.False(KeyNames.TryParseDrag(key, out _, out _), key);
        }
    }

    [Fact]
    public void KeyNames_ParseDragAt()
    {
        (string Key, double X1, double Y1, double X2, double Y2)[] valid =
        [
            ("Drag:0.93,0.56,0.74,0.56", 0.93, 0.56, 0.74, 0.56),
            (" drag:0.1,0.2,0.3,0.4 ", 0.1, 0.2, 0.3, 0.4)
        ];
        foreach ((string key, double x1, double y1, double x2, double y2) in valid)
        {
            Assert.True(KeyNames.TryParseDragAt(key, out double a, out double b, out double c, out double d), key);
            Assert.Equal(x1, a, 4);
            Assert.Equal(y1, b, 4);
            Assert.Equal(x2, c, 4);
            Assert.Equal(y2, d, 4);
        }

        string[] invalid = ["Drag:-0.5,0", "Drag:1,2,3", "Drag:x,0.5,0.3,0.5", "Drag"];
        foreach (string key in invalid)
        {
            Assert.False(KeyNames.TryParseDragAt(key, out _, out _, out _, out _), key);
        }
    }

    [Fact]
    public void Emit_Drag_UsesSourceAndDelta()
    {
        var injector = new FakeInjector();
        var probe = new DragProbe();
        var sink = new SendInputActionSink(Target, KeyMap, injector, probe);

        bool sent = sink.Emit(new ActionIntent("swipe", 200, 1, 0.8, 0.5));

        Assert.True(sent);
        Assert.Equal((800, 500, 300, 500, 200), injector.Drags[0]);
        Assert.Equal(0.8, probe.Points[0].X, 4);
        Assert.Equal(0.5, probe.Points[0].Y, 4);
        Assert.Equal(0.3, probe.Points[1].X, 4);
        Assert.Equal(0.5, probe.Points[1].Y, 4);
    }

    [Fact]
    public void Emit_Drag_WithoutSource_Refuses()
    {
        var injector = new FakeInjector();
        var sink = new SendInputActionSink(Target, KeyMap, injector, new DragProbe());

        Assert.False(sink.Emit(new ActionIntent("swipe", 200)));
        Assert.Equal("click_target_absent", sink.LastRefusal);
        Assert.Empty(injector.Drags);
    }

    [Fact]
    public void Emit_Drag_PointFailure_Refuses()
    {
        var injector = new FakeInjector();
        var sink = new SendInputActionSink(Target, KeyMap, injector, new DragProbe { AllowPoint = false });

        Assert.False(sink.Emit(new ActionIntent("swipe", 200, 1, 0.8, 0.5)));
        Assert.Equal("click_out_of_client", sink.LastRefusal);
        Assert.Empty(injector.Drags);
    }

    [Fact]
    public void Emit_Drag_InjectorRefusal_ReportsNoAck()
    {
        var injector = new FakeInjector { AcceptDrag = false };
        var sink = new SendInputActionSink(Target, KeyMap, injector, new DragProbe());

        Assert.False(sink.Emit(new ActionIntent("swipe", 200, 1, 0.8, 0.5)));
        Assert.Equal("input_no_ack", sink.LastRefusal);
    }

    private static Dictionary<string, string> PageKeyMap => new(StringComparer.Ordinal)
    {
        ["page_next"] = "Drag:0.93,0.56,0.74,0.56"
    };

    [Fact]
    public void Emit_DragAt_UsesFixedPointsWithoutClickTarget()
    {
        var injector = new FakeInjector();
        var probe = new DragProbe();
        var sink = new SendInputActionSink(Target, PageKeyMap, injector, probe);

        bool sent = sink.Emit(new ActionIntent("page_next", 500));

        Assert.True(sent);
        Assert.Equal((930, 560, 740, 560, 500), injector.Drags[0]);
        Assert.Equal(0.93, probe.Points[0].X, 4);
        Assert.Equal(0.56, probe.Points[0].Y, 4);
        Assert.Equal(0.74, probe.Points[1].X, 4);
        Assert.Equal(0.56, probe.Points[1].Y, 4);
    }

    [Fact]
    public void Emit_DragAt_PointFailure_Refuses()
    {
        var injector = new FakeInjector();
        var keyMap = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["page_next"] = "Drag:0.93,0.56,0.74,0.56"
        };
        var sink = new SendInputActionSink(Target, keyMap, injector, new DragProbe { AllowPoint = false });

        Assert.False(sink.Emit(new ActionIntent("page_next", 500)));
        Assert.Equal("click_out_of_client", sink.LastRefusal);
        Assert.Empty(injector.Drags);
    }

    [Fact]
    public void Emit_DragAt_InjectorRefusal_ReportsNoAck()
    {
        var injector = new FakeInjector { AcceptDrag = false };
        var sink = new SendInputActionSink(Target, PageKeyMap, injector, new DragProbe());

        Assert.False(sink.Emit(new ActionIntent("page_next", 500)));
        Assert.Equal("input_no_ack", sink.LastRefusal);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 4)]
    [InlineData(0, 0, 10, 0, 4)]
    [InlineData(0, 0, 200, 0, 5)]
    [InlineData(0, 0, 4000, 0, 32)]
    public void Win32Injector_DragSteps_Clamps(int x1, int y1, int x2, int y2, int expected)
    {
        Assert.Equal(expected, Win32KeyInjector.DragSteps(x1, y1, x2, y2));
    }

    [Fact]
    public void Emit_Foreground_SendsParsedKey()
    {
        FakeInjector injector = new();
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());
        ActionIntent action = new("confirm", 80, 2);

        Assert.True(sink.Emit(action));
        Assert.Single(injector.Sent);
        Assert.Equal((0x45, 80, 2), injector.Sent[0]);
        Assert.Equal("", sink.LastRefusal);
    }

    [Theory]
    [InlineData("zoom_in", KeyNames.WheelDelta)]
    [InlineData("zoom_out", -KeyNames.WheelDelta)]
    public void Emit_Wheel_SendsScrollWithBurst(string verb, int delta)
    {
        FakeInjector injector = new();
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());
        ActionIntent action = new(verb, 0, 3);

        Assert.True(sink.Emit(action));
        Assert.Empty(injector.Sent);
        Assert.Single(injector.Scrolled);
        Assert.Equal((delta, 3), injector.Scrolled[0]);
        Assert.Equal("", sink.LastRefusal);
    }

    [Fact]
    public void Emit_WheelInjectorFails_ReportsNoAck()
    {
        FakeInjector injector = new() { AcceptScroll = false };
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        Assert.False(sink.Emit(new ActionIntent("zoom_in", 0, 1)));
        Assert.Equal("input_no_ack", sink.LastRefusal);
    }

    [Fact]
    public void Emit_NotForeground_RefusesWithoutSending()
    {
        FakeInjector injector = new();
        FakeProbe probe = new() { Foreground = false };
        SendInputActionSink sink = new(Target, KeyMap, injector, probe);

        Assert.False(sink.Emit(new ActionIntent("confirm", 80)));
        Assert.Empty(injector.Sent);
        Assert.Equal("not_foreground", sink.LastRefusal);
    }

    [Fact]
    public void Emit_WindowGone_Refuses()
    {
        FakeInjector injector = new();
        FakeProbe probe = new() { Alive = false };
        SendInputActionSink sink = new(Target, KeyMap, injector, probe);

        Assert.False(sink.Emit(new ActionIntent("confirm", 80)));
        Assert.Equal("window_gone", sink.LastRefusal);
    }

    [Fact]
    public void Emit_CompositeKeyMap_ReportsUnsupported()
    {
        FakeInjector injector = new();
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        Assert.False(sink.Emit(new ActionIntent("move_vec", 16)));
        Assert.Empty(injector.Sent);
        Assert.Equal("unsupported_key", sink.LastRefusal);
    }

    [Fact]
    public void Emit_ComboMap_SendsHeldKeys()
    {
        FakeInjector injector = new();
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        bool sent = sink.Emit(new ActionIntent("diagonal", 16));

        Assert.True(sent);
        Assert.Single(injector.Held);
        Assert.Equal([0x57, 0x44], injector.Held[0].Vks);
        Assert.Equal(16, injector.Held[0].HoldMs);
        Assert.Empty(injector.Sent);
    }

    [Fact]
    public void Emit_ComboMap_RejectsWhenInjectorRefuses()
    {
        FakeInjector injector = new() { AcceptHeld = false };
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        Assert.False(sink.Emit(new ActionIntent("diagonal", 16)));
        Assert.Equal("input_no_ack", sink.LastRefusal);
    }

    [Fact]
    public void Emit_MouseMove_RoundDirectionToPixels()
    {
        FakeInjector injector = new();
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        bool sent = sink.Emit(new ActionIntent("look", 0, Dx: 0.6, Dy: -0.4));

        Assert.True(sent);
        Assert.Single(injector.Moved);
        Assert.Equal(1, injector.Moved[0].Dx);
        Assert.Equal(0, injector.Moved[0].Dy);
    }

    [Fact]
    public void HoldKeys_SleepsBetweenDownAndUp()
    {
        List<string> calls = [];

        bool held = Win32KeyInjector.HoldKeys(
            [0x57, 0x44], 16,
            phase => { calls.Add($"send{phase}"); return true; },
            ms => calls.Add($"sleep{ms}"));

        Assert.True(held);
        Assert.Equal(["send0", "sleep16", "send1"], calls);
    }

    [Fact]
    public void HoldKeys_DownFails_SkipsRelease()
    {
        List<string> calls = [];

        bool held = Win32KeyInjector.HoldKeys(
            [0x57], 16,
            phase => { calls.Add($"send{phase}"); return false; },
            ms => calls.Add($"sleep{ms}"));

        Assert.False(held);
        Assert.Equal(["send0"], calls);
    }

    [Fact]
    public void Emit_MouseMove_ZeroDirection_RefusesWithoutSending()
    {
        FakeInjector injector = new();
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        Assert.False(sink.Emit(new ActionIntent("look", 0)));
        Assert.Empty(injector.Moved);
        Assert.Equal("servo_unavailable", sink.LastRefusal);
    }

    [Fact]
    public void Emit_MouseMove_RejectsWhenInjectorRefuses()
    {
        FakeInjector injector = new() { AcceptMouseMove = false };
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        Assert.False(sink.Emit(new ActionIntent("look", 0, Dx: 1)));
        Assert.Equal("input_no_ack", sink.LastRefusal);
    }

    [Fact]
    public void Emit_EmergencyKeyHeld_StaysDisarmed()
    {
        FakeInjector injector = new();
        FakeProbe probe = new() { Held = SendInputActionSink.EmergencyStopKey };
        SendInputActionSink sink = new(Target, KeyMap, injector, probe);

        Assert.False(sink.Emit(new ActionIntent("confirm", 80)));
        Assert.Equal("emergency_stop", sink.LastRefusal);
        Assert.True(sink.Disarmed);

        probe.Held = 0;
        Assert.False(sink.Emit(new ActionIntent("confirm", 80)));
        Assert.Equal("emergency_stop", sink.LastRefusal);
        Assert.Empty(injector.Sent);
    }

    [Fact]
    public void Win32KeyInjector_F12Held_RefusesAllInputAndStaysDisarmed()
    {
        FakeProbe probe = new() { Held = SendInputActionSink.EmergencyStopKey };
        Win32KeyInjector injector = new(probe);

        Assert.False(injector.Send(0x57, 80, 1));
        Assert.False(injector.SendMouseMove(100, 0));
        Assert.False(injector.SendMiddleClick());
        Assert.False(injector.SendScroll(120, 1));
        Assert.False(injector.SendClick(10, 10));
        Assert.False(injector.SendDrag(10, 10, 20, 20, 100));
        Assert.False(injector.SendHeld([0x57], 80));
        Assert.False(injector.SendTouchTap(10, 10, 1));

        probe.Held = 0;
        Assert.False(injector.Send(0x57, 80, 1));
        Assert.False(injector.SendMouseMove(100, 0));
    }

    [Fact]
    public void Win32KeyInjector_GlobalHotkey_RefusesInputAndStaysDisarmed()
    {
        bool triggered = true;
        Win32KeyInjector injector = new(new FakeProbe(), () => triggered);

        Assert.False(injector.Send(0x57, 80, 1));
        Assert.False(injector.SendMouseMove(100, 0));

        triggered = false;
        Assert.False(injector.Send(0x57, 80, 1));
    }

    [Fact]
    public void Emit_InjectorFails_ReportsNoAck()
    {
        FakeInjector injector = new() { Accept = false };
        SendInputActionSink sink = new(Target, KeyMap, injector, new FakeProbe());

        Assert.False(sink.Emit(new ActionIntent("confirm", 80)));
        Assert.Equal("input_no_ack", sink.LastRefusal);
    }

    [Fact]
    public void Throttled_InnerRefusal_IsPassedThrough()
    {
        FakeInjector injector = new();
        SendInputActionSink live = new(Target, KeyMap, injector, new FakeProbe { Foreground = false });
        ThrottledActionSink throttled = new(live, Policy(), 1);

        Assert.False(throttled.Emit(new ActionIntent("confirm", 80)));
        Assert.Equal("not_foreground", throttled.LastRefusal);
    }

    [Fact]
    public void Arm_InnerRefusal_KeepsRecordingEmpty()
    {
        FakeInjector injector = new();
        var recorder = new RecordingActionSink();
        var arm = new ArmActionSink(
            new SendInputActionSink(Target, KeyMap, injector, new FakeProbe { Foreground = false }),
            recorder);

        Assert.False(arm.Emit(new ActionIntent("confirm", 80)));
        Assert.Empty(recorder.Recorded);
    }

    [Fact]
    public void Arm_Sent_RecordsForReplay()
    {
        FakeInjector injector = new();
        var recorder = new RecordingActionSink();
        var arm = new ArmActionSink(
            new SendInputActionSink(Target, KeyMap, injector, new FakeProbe()), recorder);

        Assert.True(arm.Emit(new ActionIntent("confirm", 80)));
        Assert.Single(recorder.Recorded);
    }

    private static ActionIr Policy() => new()
    {
        KeyIntervalMs = 50,
        CooldownMs = 0,
        CooldownJitterMs = 0,
        Verbs = [new VerbDef { Id = "confirm", Burst = 1 }]
    };

    private sealed class FakeInjector : IKeyInjector
    {
        public bool Accept { get; init; } = true;
        public bool AcceptScroll { get; init; } = true;
        public bool AcceptHeld { get; init; } = true;
        public bool AcceptMouseMove { get; init; } = true;
        public bool AcceptDrag { get; init; } = true;
        public bool AcceptTouchTap { get; init; } = true;
        public bool Available => true;
        public List<(int Vk, int HoldMs, int Burst)> Sent { get; } = [];
        public List<(int Delta, int Times)> Scrolled { get; } = [];
        public List<(int[] Vks, int HoldMs)> Held { get; } = [];
        public List<(int Dx, int Dy)> Moved { get; } = [];
        public List<(int X1, int Y1, int X2, int Y2, int Ms)> Drags { get; } = [];
        public List<(int X, int Y, int Times)> Touched { get; } = [];

        public bool Send(int vk, int holdMs, int burst)
        {
            if (!Accept) { return false; }
            Sent.Add((vk, holdMs, burst));
            return true;
        }

        public bool SendScroll(int delta, int times)
        {
            if (!AcceptScroll) { return false; }
            Scrolled.Add((delta, times));
            return true;
        }

        public bool SendHeld(int[] vks, int holdMs)
        {
            if (!AcceptHeld) { return false; }
            Held.Add((vks, holdMs));
            return true;
        }

        public bool SendMouseMove(int dx, int dy)
        {
            if (!AcceptMouseMove) { return false; }
            Moved.Add((dx, dy));
            return true;
        }

        public bool SendDrag(int x1, int y1, int x2, int y2, int ms)
        {
            if (!AcceptDrag) { return false; }
            Drags.Add((x1, y1, x2, y2, ms));
            return true;
        }

        public bool SendTouchTap(int screenX, int screenY, int times)
        {
            if (!AcceptTouchTap) { return false; }
            Touched.Add((screenX, screenY, times));
            return true;
        }
    }

    private sealed class DragProbe : IFocusProbe
    {
        public bool AllowPoint { get; init; } = true;
        public int Width { get; init; } = 1000;
        public int Height { get; init; } = 1000;
        public List<(double X, double Y)> Points { get; } = [];

        public bool IsAlive(IntPtr target) => true;
        public bool IsForeground(IntPtr target) => true;
        public bool IsHeld(int vk) => false;

        public bool TryClientPoint(IntPtr target, double pctX, double pctY, out int screenX, out int screenY)
        {
            Points.Add((pctX, pctY));
            screenX = (int)(pctX * Width);
            screenY = (int)(pctY * Height);
            return AllowPoint;
        }
    }

    private sealed class FakeProbe : IFocusProbe
    {
        public bool Alive { get; init; } = true;
        public bool Foreground { get; init; } = true;
        public int Held { get; set; }

        public bool IsAlive(IntPtr target) => Alive;
        public bool IsForeground(IntPtr target) => Foreground;
        public bool IsHeld(int vk) => Held != 0 && Held == vk;
    }
}
