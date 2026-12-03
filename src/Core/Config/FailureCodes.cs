namespace AutoGameAssistant.Core.Config;

// trace.Reason的全部取值，配置failure_policy.error_codes只能从这里声明
// 产出方引用本类常量，校验按本类对账，避免表与实际产出漂移
public static class FailureCodes
{
    public const string CaptureLost = "capture_lost";
    public const string OcrUnavailable = "ocr_unavailable";
    public const string EmergencyStop = "emergency_stop";
    public const string WindowGone = "window_gone";
    public const string NotForeground = "not_foreground";
    public const string ClickOutOfClient = "click_out_of_client";
    public const string InputNoAck = "input_no_ack";
    public const string ServoUnavailable = "servo_unavailable";
    public const string UnsupportedKey = "unsupported_key";
    public const string Throttled = "throttled";
    public const string ExpectUnverifiable = "expect_unverifiable";
    public const string FallbackUnavailable = "fallback_unavailable";
    public const string FallbackExhausted = "fallback_exhausted";
    public const string CircuitBreak = "circuit_break";
    // 不知道在哪个界面/跑满拍数/配置里缺东西
    public const string TableMiss = "table_miss";
    public const string MaxTicks = "max_ticks";
    public const string VerbMissing = "verb_missing";
    public const string ClickTargetAbsent = "click_target_absent";
    public const string JumpTargetMissing = "jump_target_missing";
    public const string SuspendRequested = "suspend";
    public const string ConsecutiveGap = "consecutive_gap";

    // settle/loop:id/exit是流转标记不是故障码，不进这张表
    public static readonly HashSet<string> Produced = new(StringComparer.Ordinal)
    {
        CaptureLost, OcrUnavailable, EmergencyStop, WindowGone, NotForeground,
        ClickOutOfClient, InputNoAck, ServoUnavailable, UnsupportedKey, Throttled, ExpectUnverifiable,
        FallbackUnavailable, FallbackExhausted, CircuitBreak,
        TableMiss, MaxTicks, VerbMissing, ClickTargetAbsent, JumpTargetMissing,
        SuspendRequested, ConsecutiveGap
    };

    // 配置声明但代码不会产出的码，用于运行期告警，避免分诊表是装饰
    public static IReadOnlyList<string> Unbacked(IEnumerable<string> declared)
    {
        List<string> result = [];
        foreach (string code in declared)
        {
            if (!Produced.Contains(code)) { result.Add(code); }
        }

        return result;
    }
}
