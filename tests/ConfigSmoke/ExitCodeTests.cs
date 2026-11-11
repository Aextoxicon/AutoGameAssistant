using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ExitCodeTests
{
    [Fact]
    public void NoStop_AndReplayMatch_ReturnsOk() =>
        Assert.Equal(ExitCodes.Ok, ExitCodes.For(FailureReport.Empty, true));

    [Fact]
    public void ReplayMismatch_OverridesStopCode() =>
        Assert.Equal(
            ExitCodes.ReplayMismatch,
            ExitCodes.For(Stopped(FailureCodes.CircuitBreak), false));

    [Fact]
    public void OrdinaryStop_ReturnsSuspended() =>
        Assert.Equal(
            ExitCodes.Suspended,
            ExitCodes.For(Stopped(FailureCodes.TableMiss), true));

    [Theory]
    [InlineData(FailureCodes.CircuitBreak)]
    [InlineData(FailureCodes.FallbackExhausted)]
    public void UnrecoverableStop_ReturnsHalted(string code) =>
        Assert.Equal(ExitCodes.Halted, ExitCodes.For(Stopped(code), true));

    private static FailureReport Stopped(string code) => new(
        true,
        new FailureTick(code, FailureCategory.Fault, false, 1, "loop", "", State.Fail),
        [], 0, 0, []);
}
