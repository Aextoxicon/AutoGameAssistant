using AutoGameAssistant.Core.Spatial;

namespace AutoGameAssistant.Tests;

public class SpatialReflectorTests
{
    private static SpatialReading Reading(double along, double err, string blockedBy = "clear", int clearance = 70) =>
        new(
            Heading: 0,
            Bearing: err,
            Err: err,
            AlongPx: along,
            LateralPx: 0,
            ClearancePx: clearance,
            BlockedBy: blockedBy,
            OpenDirDeg: 90,
            OpenClearancePx: 60,
            TargetX: 100,
            TargetY: 50);

    [Fact]
    public void ApproachingTarget_StaysOkUntilArrive()
    {
        var reflector = new SpatialReflector(new ReflectOptions(StallTicks: 4, ArrivePx: 10));
        Assert.Equal("ok", reflector.Update(Reading(60, 5)).Status);
        Assert.Equal("ok", reflector.Update(Reading(50, 5)).Status);
        Assert.Equal("ok", reflector.Update(Reading(40, 5)).Status);
        Assert.Equal("arrived", reflector.Update(Reading(8, 5)).Status);
    }

    [Fact]
    public void AlongNotImproving_TriggersStalled()
    {
        var reflector = new SpatialReflector(new ReflectOptions(StallTicks: 4, ArrivePx: 10));
        reflector.Update(Reading(60, 5));
        reflector.Update(Reading(60, 5));
        reflector.Update(Reading(60, 5));
        reflector.Update(Reading(60, 5));
        ReflectVerdict verdict = reflector.Update(Reading(60, 5));
        Assert.Equal("stalled", verdict.Status);
        Assert.Contains("空向90°", verdict.Message);
    }

    [Fact]
    public void ProgressResetsStallCounter()
    {
        var reflector = new SpatialReflector(new ReflectOptions(StallTicks: 4, ArrivePx: 10));
        reflector.Update(Reading(60, 5));
        reflector.Update(Reading(60, 5));
        reflector.Update(Reading(60, 5));
        Assert.Equal("ok", reflector.Update(Reading(45, 5)).Status);
        reflector.Update(Reading(45, 5));
        reflector.Update(Reading(45, 5));
        reflector.Update(Reading(45, 5));
        Assert.Equal("stalled", reflector.Update(Reading(45, 5)).Status);
    }

    [Fact]
    public void PersistentYawError_TriggersYawed()
    {
        var reflector = new SpatialReflector(new ReflectOptions(YawTicks: 3, YawTolDeg: 25));
        reflector.Update(Reading(60, 40));
        reflector.Update(Reading(55, 40));
        ReflectVerdict verdict = reflector.Update(Reading(50, 40));
        Assert.Equal("yawed", verdict.Status);
        Assert.Contains("bearing=40", verdict.Message);
    }

    [Fact]
    public void YawRecoversWhenBackInTolerance()
    {
        var reflector = new SpatialReflector(new ReflectOptions(YawTicks: 3, YawTolDeg: 25));
        reflector.Update(Reading(60, 40));
        reflector.Update(Reading(55, 40));
        Assert.Equal("ok", reflector.Update(Reading(50, 10)).Status);
    }

    [Fact]
    public void LostTargetTicksIntoLost()
    {
        var reflector = new SpatialReflector(new ReflectOptions(LostTicks: 3));
        Assert.Equal("ok", reflector.Update(null).Status);
        Assert.Equal("ok", reflector.Update(null).Status);
        Assert.Equal("lost", reflector.Update(null).Status);
    }

    [Fact]
    public void TargetBackRestoresOk()
    {
        var reflector = new SpatialReflector(new ReflectOptions(LostTicks: 2));
        reflector.Update(null);
        Assert.Equal("lost", reflector.Update(null).Status);
        Assert.Equal("ok", reflector.Update(Reading(50, 5)).Status);
    }
}
