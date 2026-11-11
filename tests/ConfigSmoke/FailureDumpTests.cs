using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

// 停机才落材料，落的是那条停机原因和那一帧
public class FailureDumpTests
{
    [Fact]
    public void Stopped_WritesLogAndReadableFrame()
    {
        string root = TempRoot();
        try
        {
            EpisodeResult result = Result(stop: new FailureTick(
                "expect_unverifiable", FailureCategory.Fault, false,
                7, "enter_career", "primary_button", State.Fail));

            string? dir = FailureDump.Save(
                root, new DateTime(2026, 11, 17, 21, 59, 36), "config/game.example.json",
                "build/trace.jsonl", result, Frame(3, 2), replayOk: false);

            Assert.NotNull(dir);
            Assert.Equal(Path.Combine(root, "20261117-215936-expect_unverifiable"), dir);

            string[] log = File.ReadAllLines(Path.Combine(dir!, "failure.log"));
            Assert.Contains(log, x => x.StartsWith("stop", StringComparison.Ordinal)
                && x.Contains("expect_unverifiable") && x.Contains("@tick7"));
            Assert.Contains(log, x => x == "replay   MISMATCH");
            Assert.Contains(log, x => x == "trace    build/trace.jsonl");
            Assert.Contains(log, x => x.StartsWith("triage   A fix_ir", StringComparison.Ordinal));

            // 写出的是自己能读回来的32位BMP
            RoiFrame saved = FrameImage.LoadBmp(Path.Combine(dir!, "frame.bmp"));
            Assert.Equal(3, saved.Width);
            Assert.Equal(2, saved.Height);
            Assert.Equal(24, saved.Bgra.Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NotStopped_WritesNothing()
    {
        string root = TempRoot();
        try
        {
            string? dir = FailureDump.Save(
                root, new DateTime(2026, 11, 17, 22, 0, 0), "config/game.example.json",
                null, Result(stop: null), Frame(2, 2), replayOk: true);

            Assert.Null(dir);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public void SameStamp_DoesNotOverwrite()
    {
        string root = TempRoot();
        try
        {
            EpisodeResult result = Result(stop: new FailureTick(
                "table_miss", FailureCategory.Fault, false, 3, "a", "go", State.Fail));
            var stamp = new DateTime(2026, 11, 17, 22, 1, 0);

            string? first = FailureDump.Save(root, stamp, "c.json", null, result, null, true);
            string? second = FailureDump.Save(root, stamp, "c.json", null, result, null, true);

            Assert.NotEqual(first, second);
            // 没有可用帧时日志里要写明，而不是静默少一行
            Assert.Contains(
                File.ReadAllLines(Path.Combine(second!, "failure.log")),
                x => x == "frame    <no frame>");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static EpisodeResult Result(FailureTick? stop) => new(
        8, 2, stop is not null, [],
        new FailureReport(
            stop is not null, stop, stop is null ? [] : [stop], 0, 0,
            stop is null ? [] : [new TriageHit(TriageClass.A, "text_replay_reproducible", "fix_ir", "replay MISMATCH")]));

    private static RoiFrame Frame(int width, int height) =>
        new("screen", 0, new byte[width * height * 4], width, height, width * 4);

    private static string TempRoot() =>
        Path.Combine(Path.GetTempPath(), "aga-fail-" + Guid.NewGuid().ToString("N"));
}
