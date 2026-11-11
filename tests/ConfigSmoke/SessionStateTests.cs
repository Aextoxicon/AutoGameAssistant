using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Model;
using Xunit;

namespace AutoGameAssistant.Tests;

public class SessionStateTests
{
    [Fact]
    public void RecordGap_ReachesThreshold_ReturnsTrue()
    {
        var s = new SessionState(consecutiveGapThreshold: 3, recalibrationBudget: 3);
        Assert.False(s.RecordGap("g1"));
        Assert.False(s.RecordGap("g2"));
        Assert.True(s.RecordGap("g3"));
        Assert.Equal(3, s.ConsecutiveGapCount);
    }

    [Fact]
    public void ResolveGap_ResetsConsecutiveCount()
    {
        var s = new SessionState(3, 3);
        s.RecordGap("g1");
        s.RecordGap("g2");
        s.ResolveGap();
        Assert.Equal(0, s.ConsecutiveGapCount);
    }

    [Fact]
    public void TryConsumeRecalibration_StopsAtBudget()
    {
        var s = new SessionState(3, recalibrationBudget: 2);
        Assert.True(s.TryConsumeRecalibration());
        Assert.True(s.TryConsumeRecalibration());
        Assert.False(s.TryConsumeRecalibration());
        Assert.True(s.RecalibrationBudgetExhausted);
        Assert.Equal(2, s.RecalibrationUsed);
    }

    [Fact]
    public void RecordGap_TracksFingerprintsForDedup()
    {
        var s = new SessionState(3, 3);
        Assert.False(s.IsKnownGap("g1"));
        s.RecordGap("g1");
        Assert.True(s.IsKnownGap("g1"));
    }

    [Fact]
    public void FromEscalation_ReadsConsecutiveThresholdAndBudget()
    {
        var esc = new EscalationDef { ConsecutiveGapThreshold = 5, MaxPerEpisode = 4 };
        var s = SessionState.FromEscalation(esc);
        Assert.Equal(5, s.ConsecutiveGapThreshold);
        Assert.Equal(4, s.RecalibrationBudget);
    }
}
