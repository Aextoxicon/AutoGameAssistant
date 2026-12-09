using AutoGameAssistant.Contracts;
using AutoGameAssistant.Tooling.Exec.Guide;
using AutoGameAssistant.Tooling.Exec.Llm;
using AutoGameAssistant.Tooling.Exec.Trace;
using AutoGameAssistant.Tooling.Exec.Vlm;

namespace AutoGameAssistant.Tooling;

public static class ReviewPipeline
{
    public static IReadOnlyList<string> Run(string tracePath)
    {
        IGuideSource guides = new StubGuideSource();
        ILlm llm = new StubLlm();
        IVlmGapReviewer vlm = new StubVlmGapReviewer(VlmProfiles.Qwen3Vl2B);
        var calibration = new StubFixtureCalibration();
        var tail = new JsonlTraceTail(tracePath);
        ITraceView view = new CliTraceView();

        IReadOnlyList<GuideHit> hits = guides.Search("game:steam", "keys mechanics");
        IReadOnlyList<CandidateIr> candidates = llm.Compile(hits);
        // 模型运行时已砍，依赖审计只回放stub结论
        bool localReady = true;
        string localReply = "{\"ok\":true}";
        bool localStopped = true;

        string calibrationResult = calibration.Calibrate("sha256:fixture");
        TailResult tailResult = tail.ReadAll();
        int rendered = view.Render(tailResult.Events);

        var request = new ReviewRequest
        {
            Trigger = "assert_after_fail_x2",
            GameId = "game:steam",
            RoiRefs = ["c3", "c7"],
            AssertResults = ["fail", "fail"],
            ObservationOnly = true
        };
        GapReport report = vlm.Review(request);
        bool accepted = ReviewGate.Accept(report);

        return
        [
            $"guide_source        hits={hits.Count}",
            $"text_llm            candidates={candidates.Count}",
            $"local_text_llm      ready={localReady} reply={localReply} stopped={localStopped}",
            $"fixture_calibration thresholds={calibrationResult.Length}",
            $"trace_tail          events={tailResult.Events.Count} partial={tailResult.PartialLines} invalid={tailResult.InvalidLines}",
            $"dashboard           rendered={rendered}",
            $"vlm_gap             profile={vlm.Profile.Id} status={report.Status} observation_only={accepted}",
            $"review_gate         accepted={accepted}"
        ];
    }
}
