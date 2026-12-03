using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ServoControllerTests
{
    [Fact]
    public void Steer_CenteredTarget_IsInDeadzone()
    {
        ServoCommand cmd = new ServoController().Steer(50, 50, 100, 100);

        Assert.True(cmd.InDeadzone);
        Assert.Equal(0, cmd.Dx);
        Assert.Equal(0, cmd.Dy);
    }

    [Fact]
    public void Steer_RightAndBelow_PointsPositiveBothAxes()
    {
        ServoCommand cmd = new ServoController().Steer(75, 75, 100, 100);

        Assert.False(cmd.InDeadzone);
        Assert.True(cmd.Dx > 0);
        Assert.True(cmd.Dy > 0);
    }

    [Fact]
    public void Steer_LeftAndAbove_PointsNegativeBothAxes()
    {
        ServoCommand cmd = new ServoController().Steer(25, 25, 100, 100);

        Assert.True(cmd.Dx < 0);
        Assert.True(cmd.Dy < 0);
    }

    [Fact]
    public void Steer_ErrorNormalizedToHalfFrame()
    {
        ServoCommand cmd = new ServoController().Steer(100, 100, 100, 100);

        Assert.Equal(1, cmd.Dx);
        Assert.Equal(1, cmd.Dy);
    }

    [Fact]
    public void Steer_OutsideDeadzone_StillReturnsNonZero()
    {
        ServoController servo = new(deadzonePct: 0.05);

        ServoCommand cmd = servo.Steer(54, 50, 100, 100);

        Assert.False(cmd.InDeadzone);
        Assert.Equal(0.08, cmd.Dx, 6);
    }

    [Fact]
    public void Steer_InsideDeadzone_ForcesZero()
    {
        ServoController servo = new(deadzonePct: 0.1);

        ServoCommand cmd = servo.Steer(54, 50, 100, 100);

        Assert.True(cmd.InDeadzone);
        Assert.Equal(0, cmd.Dx);
    }

    [Fact]
    public void Steer_GainScalesErrorButClampsToUnit()
    {
        ServoCommand scaled = new ServoController(gain: 0.5).Steer(100, 50, 100, 100);
        ServoCommand clamped = new ServoController(gain: 2).Steer(100, 50, 100, 100);

        Assert.Equal(0.5, scaled.Dx);
        Assert.Equal(1, clamped.Dx);
    }

    [Fact]
    public void SteerNormalized_MatchesPixelPath()
    {
        ServoCommand normalized = new ServoController().SteerNormalized(0.75, 0.25);
        ServoCommand pixels = new ServoController().Steer(150, 25, 200, 100);

        Assert.Equal(pixels.Dx, normalized.Dx, 6);
        Assert.Equal(pixels.Dy, normalized.Dy, 6);
    }

    [Fact]
    public void Steer_ZeroSize_IsInDeadzone()
    {
        ServoCommand cmd = new ServoController().Steer(0, 0, 0, 0);

        Assert.True(cmd.InDeadzone);
        Assert.Equal(0, cmd.Dx);
        Assert.Equal(0, cmd.Dy);
    }
}
