using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 退出码只描述episode结果，参数与IO错误沿用64..78
public static class ExitCodes
{
    public const int Ok = 0;
    public const int ReplayMismatch = 1;
    public const int Suspended = 2;
    public const int Halted = 3;

    public static int For(FailureReport report, bool replayOk)
    {
        if (!replayOk) { return ReplayMismatch; }
        if (!report.Stopped || report.StopReason is null) { return Ok; }

        string code = report.StopReason.Code;
        return code is FailureCodes.CircuitBreak or FailureCodes.FallbackExhausted
            ? Halted
            : Suspended;
    }
}
