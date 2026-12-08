using System.Globalization;
using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Mcp;

// plan失败现场:最后一帧+failure.log，排障不用重新复现
internal static class PlanFailureDump
{
    // 测试可重定向
    internal static string Root = Path.Combine("build", "failures");

    public static void Save(string planName, string error)
    {
        try
        {
            string dir = FreePath(Root, $"{DateTime.Now:yyyyMMdd-HHmmss}-plan");
            Directory.CreateDirectory(dir);
            string frameNote = "<no frame>";
            if (WindowObservationService.CaptureFrame(planName) is { } frame && frame.Bgra.Length > 0)
            {
                FrameImage.SaveBmp(Path.Combine(dir, "frame.bmp"), frame);
                frameNote = "frame.bmp";
            }
            File.WriteAllLines(Path.Combine(dir, "failure.log"),
            [
                $"time     {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}",
                $"plan     window={planName}",
                $"error    {error}",
                $"frame    {frameNote}"
            ]);
        }
        catch
        {
            // 落盘失败不影响主流程
        }
    }

    // 同一秒连续失败不能互相覆盖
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
