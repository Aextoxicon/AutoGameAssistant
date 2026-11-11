using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Tooling.Exec.Vlm;

// VLM缺口审核契约：看图识别运行期/编译期的gap，产出GapReport（运行期升级路径复用此接口）
public interface IVlmGapReviewer
{
    string Id { get; }
    VlmProfile Profile { get; }
    GapReport Review(ReviewRequest request);
}

public sealed class StubVlmGapReviewer : IVlmGapReviewer
{
    public StubVlmGapReviewer(VlmProfile profile) => Profile = profile;

    public string Id => "vlm_gap";
    public VlmProfile Profile { get; }

    public GapReport Review(ReviewRequest request) => new()
    {
        Trigger = request.Trigger,
        GapFingerprint = "sha256:pending",
        NoCoords = Profile.NoCoords,
        NoActions = Profile.NoActions,
        NoVerdict = Profile.NoVerdict,
        Status = ExperienceStatus.Hypothesis
    };
}

public static class ReviewGate
{
    public static bool Accept(GapReport report) =>
        report.NoCoords
        && report.NoActions
        && report.NoVerdict
        && report.Status == ExperienceStatus.Hypothesis;
}

public sealed class StubFixtureCalibration
{
    public string Id => "fixture_calibration";

    public string Calibrate(string _) => "";
}
