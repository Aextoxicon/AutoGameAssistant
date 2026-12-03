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
        ["look"] = "MouseMove"
    };

    [Theory]
    [InlineData("E", 0x45)]
    [InlineData("e", 0x45)]
    [InlineData("7", 0x37)]
    [InlineData("Esc", 0x1B)]
    [InlineData("space", 0x20)]
    [InlineData(" Enter ", 0x0D)]
    public void KeyNames_SingleKey_Parses(string key, int expected)
    {
        Assert.True(KeyNames.TryParse(key, out int vk));
        Assert.Equal(expected, vk);
    }

    [Theory]
    [InlineData("WASD")]
    [InlineData("MouseMove")]
    [InlineData("")]
    [InlineData("NoSuchKey")]
    public void KeyNames_CompositeOrUnknown_Rejects(string key)
    {
        Assert.False(KeyNames.TryParse(key, out _));
    }

    [Theory]
    [InlineData("W+D", 0x57, 0x44)]
    [InlineData("Ctrl+R", 0x11, 0x52)]
    public void KeyNames_Combo_ParsesEachSegment(string key, int first, int second)
    {
        Assert.True(KeyNames.TryParseCombo(key, out int[] vks));
        Assert.Equal([first, second], vks);
    }

    [Theory]
    [InlineData("WASD")]
    [InlineData("W+NoSuchKey")]
    [InlineData("W+")]
    public void KeyNames_ComboRejectsBadSegments(string key)
    {
        Assert.False(KeyNames.TryParseCombo(key, out _));
    }

    [Theory]
    [InlineData("WheelUp", 120)]
    [InlineData("wheelup", 120)]
    [InlineData("WheelDown", -120)]
    [InlineData(" WHEELDOWN ", -120)]
    public void KeyNames_Wheel_ParsesToDelta(string key, int expected)
    {
        Assert.True(KeyNames.TryParseWheel(key, out int delta));
        Assert.Equal(expected, delta);
    }

    [Theory]
    [InlineData("E")]
    [InlineData("WASD")]
    [InlineData("")]
    [InlineData("Wheel")]
    public void KeyNames_Wheel_RejectsNonWheel(string key)
    {
        Assert.False(KeyNames.TryParseWheel(key, out _));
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

        // 松开也不恢复
        probe.Held = 0;
        Assert.False(sink.Emit(new ActionIntent("confirm", 80)));
        Assert.Equal("emergency_stop", sink.LastRefusal);
        Assert.Empty(injector.Sent);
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
        public bool Available => true;
        public List<(int Vk, int HoldMs, int Burst)> Sent { get; } = [];
        public List<(int Delta, int Times)> Scrolled { get; } = [];
        public List<(int[] Vks, int HoldMs)> Held { get; } = [];
        public List<(int Dx, int Dy)> Moved { get; } = [];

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
