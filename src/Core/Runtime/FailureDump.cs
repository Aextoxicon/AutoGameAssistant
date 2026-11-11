using System.Globalization;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 停机时落一份可离线复现的材料：失败那一帧的截图+一行结论日志
// 只写目录，不改运行期行为，没停机就什么都不写
public static class FailureDump
{
    public static string? Save(
        string root,
        DateTime stamp,
        string configPath,
        string? tracePath,
        EpisodeResult result,
        RoiFrame? frame,
        bool replayOk)
    {
        if (result.Failure.StopReason is not { } stop)
        {
            return null;
        }

        string dir = FreePath(root, $"{stamp:yyyyMMdd-HHmmss}-{stop.Code}");
        Directory.CreateDirectory(dir);

        bool hasFrame = frame is { } image && image.Bgra.Length > 0;
        if (hasFrame)
        {
            FrameImage.SaveBmp(Path.Combine(dir, "frame.bmp"), frame!.Value);
        }

        List<string> lines =
        [
            $"time     {stamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}",
            $"config   {configPath}",
            $"manifest {(result.Events.Count > 0 ? result.Events[0].ManifestHash : "")}",
            $"stop     {stop.Code} @tick{stop.Tick} {stop.LoopId} ({stop.Category}, recoverable={stop.Recoverable})",
            $"signal   {stop.SignalId}",
            $"ticks    {result.Ticks} actions={result.Actions} gaps={result.Failure.Gaps}",
            $"replay   {(replayOk ? "match" : "MISMATCH")}",
            $"frame    {(hasFrame ? "frame.bmp" : "<no frame>")}",
            $"trace    {tracePath ?? "<not written>"}"
        ];

        foreach (TriageHit hit in result.Failure.Triage)
        {
            lines.Add($"triage   {hit.Class} {hit.Action} [{hit.Signal}] {hit.Evidence}");
        }

        File.WriteAllLines(Path.Combine(dir, "failure.log"), lines);
        return dir;
    }

    // 同一秒同一码连续失败时不能互相覆盖
    private static string FreePath(string root, string name)
    {
        string path = Path.Combine(root, name);
        for (int i = 1; Directory.Exists(path); i++)
        {
            path = Path.Combine(root, $"{name}-{i}");
        }

        return path;
    }
}
