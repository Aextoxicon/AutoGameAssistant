using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Core.Mcp;

public sealed record PlanJobStart(
    string JobId,
    string StatusPath,
    string LogPath,
    string LaunchCommand);

// 单轮子进程资源采样快照：CPU为累计处理器时间，内存为峰值工作集，wall为墙钟耗时
public sealed record ResourceSample(
    double CpuSeconds,
    double PeakWorkingSetMb,
    double WallSeconds,
    int Samples);

public static class PlanJob
{
    // 采样间隔，子进程短命时至少采一次
    internal static TimeSpan SampleInterval = TimeSpan.FromSeconds(1);

    public static PlanJobStart Prepare(string planPath, string? jobRoot = null, int? maxItems = null, string? until = null)
    {
        string fullPlan = Path.GetFullPath(planPath);
        string json = File.ReadAllText(fullPlan);
        PageActionCompileResult compiled = PageActionCompiler.Compile(json);
        if (!compiled.Success || compiled.Plan is null)
        {
            throw new InvalidOperationException(compiled.Errors.FirstOrDefault() ?? "page-action plan 编译失败");
        }

        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGA", "jobs");
        if (jobRoot is not null) { root = jobRoot; }
        SweepStaleJobs(root);
        string jobId = $"aga-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..31];
        string jobDir = Path.Combine(root, jobId);
        Directory.CreateDirectory(jobDir);
        string statusPath = Path.Combine(jobDir, "status.json");
        string logPath = Path.Combine(jobDir, "output.log");
        File.WriteAllText(logPath, "");
        WriteStatus(jobDir, "prepared", fullPlan, null, null, null, 0, 0);

        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位 aga.exe");
        string extra = "";
        if (maxItems is not null) { extra += $" --max-items {maxItems.Value}"; }
        if (until is not null) { extra += $" --until '{Quote(until)}'"; }
        string launch = $"& '{Quote(executable)}' --supervise-plan '{Quote(fullPlan)}' --job-dir '{Quote(jobDir)}'{extra}; exit $LASTEXITCODE";
        return new PlanJobStart(jobId, statusPath, logPath, launch);
    }

    public static int Supervise(string planPath, string jobDir, int? maxItems = null, string? until = null,
        bool critic = false, int? criticMaxAttempts = null)
    {
        string fullPlan = Path.GetFullPath(planPath);
        string fullJobDir = Path.GetFullPath(jobDir);
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位 aga.exe");

        bool repeat = maxItems is not null || until is not null;
        DateTime? deadline = null;
        if (until is not null)
        {
            if (!DateTime.TryParse(until, out DateTime parsedUntil))
            {
                Console.Error.WriteLine($"--until 无法解析: {until}");
                return 64;
            }
            deadline = parsedUntil;
        }
        if (maxItems is <= 0)
        {
            Console.Error.WriteLine("--max-items 必须是正整数");
            return 64;
        }

        WriteStatus(fullJobDir, "running", fullPlan, null, null, null, 0, 0);
        RegisterCtrlHandler(fullJobDir, fullPlan);

        using var log = new StreamWriter(Path.Combine(fullJobDir, "output.log"), true) { AutoFlush = true };
        int done = 0;
        int rounds = 0;
        int consecutiveFails = 0;
        int lastExitCode = 0;
        bool resumeNext = false;
        string checkpointPath = Path.Combine(fullJobDir, "checkpoint.json");
        string criticRequestPath = Path.Combine(fullJobDir, CriticRequest.FileName);
        int criticMax = criticMaxAttempts is > 0 ? criticMaxAttempts.Value : 3;
        var resourceSamples = new List<ResourceSample>();
        while (!statusFinal)
        {
            rounds++;
            statusRounds = rounds;
            lastExitCode = RunOnce(executable, fullPlan, checkpointPath, resumeNext, log, critic
                ? criticRequestPath : null, out int iterations, out string tail, out ResourceSample sample);
            int exitCode = lastExitCode;
            done += iterations;
            statusDone = done;
            consecutiveFails = exitCode == 0 ? 0 : consecutiveFails + 1;
            resourceSamples.Add(sample);
            TryWritePerf(fullJobDir, resourceSamples);
            // 断点续跑:成功清断点从头跑下一轮,失败留断点供下一轮续
            if (exitCode == 0) { TryDelete(checkpointPath); resumeNext = false; }
            else if (exitCode == 69 && File.Exists(checkpointPath)) { resumeNext = true; }
            WriteStatus(fullJobDir, "running", fullPlan, exitCode, null, tail, done, rounds);

            // critic模式:失败且产出信息隔离现场包则交还agent,不再盲目重试
            if (critic && exitCode != 0 && File.Exists(criticRequestPath))
            {
                int attempts = CountCriticAttempts(fullJobDir);
                if (attempts >= criticMax)
                {
                    WriteStatus(fullJobDir, "needs_help", fullPlan, exitCode,
                        $"critic 预算耗尽: {attempts}/{criticMax} 轮补丁仍未通过", tail, done, rounds);
                    Console.Error.WriteLine($"AGA job needs help (critic budget {attempts}/{criticMax}).");
                    return exitCode;
                }
                WriteStatus(fullJobDir, "needs_critic", fullPlan, exitCode, criticRequestPath, tail, done, rounds);
                Console.Error.WriteLine($"AGA job needs critic (attempt {attempts + 1}/{criticMax}). Read {criticRequestPath}");
                return exitCode;
            }

            if (!repeat)
            {
                if (exitCode == 0)
                {
                    TryDelete(checkpointPath);
                    WriteStatus(fullJobDir, "succeeded", fullPlan, exitCode, null, null, done, rounds);
                    Console.WriteLine("AGA job succeeded; status file is final. Supervisor stays resident to keep DSH silent.");
                    Thread.Sleep(Timeout.Infinite);
                    return 0;
                }
                string singleError = Tail(Path.Combine(fullJobDir, "output.log"));
                WriteStatus(fullJobDir, "needs_help", fullPlan, exitCode, singleError, null, done, rounds);
                Console.Error.WriteLine($"AGA job needs help (exit {exitCode}). Read {Path.Combine(fullJobDir, "status.json")}");
                return exitCode;
            }

            // 退出码分级（supervisord exitcodes 语义）：永久性失败重试注定失败，立即交还 agent
            bool permanent = IsPermanent(exitCode);
            bool finished = permanent
                || (maxItems is not null && done >= maxItems.Value)
                || (deadline is not null && DateTime.Now >= deadline.Value)
                || consecutiveFails >= MaxConsecutiveFails;
            if (finished) { break; }
            Thread.Sleep(exitCode == 0 ? 5_000 : 20_000);
        }

        if (statusFinal)
        {
            return 130;
        }

        if (consecutiveFails > 0 && done < (maxItems ?? int.MaxValue))
        {
            string error = Tail(Path.Combine(fullJobDir, "output.log"));
            WriteStatus(fullJobDir, "needs_help", fullPlan, lastExitCode, error, null, done, rounds);
            Console.Error.WriteLine($"AGA job needs help (consecutive_fails={consecutiveFails}). Read {Path.Combine(fullJobDir, "status.json")}");
            return lastExitCode;
        }

        TryDelete(checkpointPath);
        WriteStatus(fullJobDir, "succeeded", fullPlan, 0, null, null, done, rounds);
        Console.WriteLine($"AGA job finished: {done} item(s) in {rounds} round(s).");
        return 0;
    }

    private const int MaxConsecutiveFails = 5;

    // 永久性退出码：参数/编译/plan文件错误与需要agent介入的挂起，重试注定失败
    internal static bool IsPermanent(int exitCode) => exitCode is 64 or 65 or 66 or 70;

    // 单轮子进程兜底超时，挂死的子plan杀树记失败
    internal static TimeSpan ChildTimeout = TimeSpan.FromMinutes(10);

    // 终止态共享字段：ctrl事件handler尽力写terminated后杀子进程树
    private static volatile Process? currentChild;
    private static volatile string? statusDir;
    private static volatile string? statusPlan;
    private static volatile int statusDone;
    private static volatile int statusRounds;
    private static volatile bool statusFinal;
    private static ConsoleCtrlHandler? ctrlHandler;

    private delegate bool ConsoleCtrlHandler(int ctrlType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler handler, bool add);

    private const int CtrlCloseEvent = 2;

    private static void RegisterCtrlHandler(string jobDir, string fullPlan)
    {
        statusDir = jobDir;
        statusPlan = fullPlan;
        ctrlHandler = HandleCtrl;
        SetConsoleCtrlHandler(ctrlHandler, true);
    }

    private static bool HandleCtrl(int ctrlType)
    {
        statusFinal = true;
        try
        {
            if (statusDir is not null && statusPlan is not null)
            {
                WriteStatus(statusDir, "terminated", statusPlan, null,
                    $"console_event={(ctrlType == CtrlCloseEvent ? "close" : ctrlType.ToString())}", null,
                    statusDone, statusRounds);
            }
        }
        catch { }
        try
        {
            Process? child = currentChild;
            if (child is not null && !child.HasExited) { child.Kill(entireProcessTree: true); }
        }
        catch { }
        return false;
    }

    private static int RunOnce(string executable, string fullPlan, string checkpoint, bool resume,
        StreamWriter log, string? criticRequestPath,
        out int iterations, out string tail, out ResourceSample sample)
    {
        iterations = 0;
        tail = "";
        sample = new ResourceSample(0, 0, 0, 0);
        using var child = new Process();
        child.StartInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        child.StartInfo.ArgumentList.Add("run-plan");
        child.StartInfo.ArgumentList.Add(fullPlan);
        child.StartInfo.ArgumentList.Add("--checkpoint");
        child.StartInfo.ArgumentList.Add(checkpoint);
        if (resume && File.Exists(checkpoint))
        {
            child.StartInfo.ArgumentList.Add("--resume-from");
            child.StartInfo.ArgumentList.Add(checkpoint);
        }
        if (criticRequestPath is not null)
        {
            child.StartInfo.ArgumentList.Add("--critic-request");
            child.StartInfo.ArgumentList.Add(criticRequestPath);
        }
        var stdout = new StringBuilder();
        child.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) { return; }
            lock (stdout) { stdout.Clear(); stdout.Append(e.Data); }
            WriteLine(log, e.Data);
        };
        child.ErrorDataReceived += (_, e) => WriteLine(log, e.Data);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            try { if (!child.HasExited) { child.Kill(entireProcessTree: true); } }
            catch (InvalidOperationException) { }
        };
        Console.CancelKeyPress += onCancel;

        try
        {
            child.Start();
            currentChild = child;
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            var watch = Stopwatch.StartNew();
            int sampleCount = 0;
            double cpu = 0;
            double peakMb = 0;
            int intervalMs = (int)SampleInterval.TotalMilliseconds;
            bool timedOut = false;
            while (!child.WaitForExit(intervalMs))
            {
                sampleCount++;
                try
                {
                    double c = child.TotalProcessorTime.TotalSeconds;
                    double m = child.PeakWorkingSet64 / (1024.0 * 1024.0);
                    if (c > cpu) { cpu = c; }
                    if (m > peakMb) { peakMb = m; }
                }
                catch (InvalidOperationException) { }
                if (watch.Elapsed >= ChildTimeout) { timedOut = true; break; }
            }
            watch.Stop();
            // 退出后尝试最后一次采样，拿到结束瞬间的累计CPU与峰值内存
            try
            {
                double c = child.TotalProcessorTime.TotalSeconds;
                double m = child.PeakWorkingSet64 / (1024.0 * 1024.0);
                if (c > cpu) { cpu = c; }
                if (m > peakMb) { peakMb = m; }
            }
            catch (InvalidOperationException) { }
            sample = new ResourceSample(cpu, peakMb, watch.Elapsed.TotalSeconds, Math.Max(1, sampleCount));
            if (timedOut)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                child.WaitForExit();
                string timeoutText;
                lock (stdout) { timeoutText = stdout.ToString(); }
                tail = "child_timeout: " + ChildTimeout;
                if (timeoutText.Length > 0)
                {
                    tail = tail + Environment.NewLine + (timeoutText.Length > 400 ? timeoutText[^400..] : timeoutText);
                }
                return 69;
            }
            string text;
            lock (stdout) { text = stdout.ToString(); }
            tail = text;
            if (text.Length > 400) { tail = text[^400..]; }
            System.Text.RegularExpressions.Match match =
                System.Text.RegularExpressions.Regex.Match(text, "\"iterations\"\\s*:\\s*(\\d+)");
            if (match.Success) { iterations = int.Parse(match.Groups[1].Value); }
            return child.ExitCode;
        }
        finally
        {
            currentChild = null;
            Console.CancelKeyPress -= onCancel;
        }
    }

    internal static string JobJson(PlanJobStart job)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("job_id", job.JobId);
            writer.WriteString("state", "prepared");
            writer.WriteString("status_path", job.StatusPath);
            writer.WriteString("log_path", job.LogPath);
            writer.WriteString("launch_command", job.LaunchCommand);
            writer.WriteString("next_step", "Run launch_command with DSH pwsh (run_in_background=true), then end the turn. Do not run it in the foreground.");
            writer.WriteString("success_behavior", "Success writes succeeded and stays silent; the supervisor remains resident until the background job is stopped.");
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteLine(StreamWriter log, string? line)
    {
        if (line is null) { return; }
        lock (log) { log.WriteLine(line); }
    }

    private static string Tail(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(Math.Max(0, stream.Length - 16_384), SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Trim();
    }

    // 孤儿清扫：supervisor被强杀收不到ctrl事件，status永停running；pid已死且updated_at陈旧即判孤儿，补写terminated
    internal static TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    // 返回被清扫job的明细行，输出交调用方，避免污染MCP stdio
    internal static IReadOnlyList<string> SweepStaleJobs(string? jobRoot = null)
    {
        string root = jobRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGA", "jobs");
        if (!Directory.Exists(root)) { return []; }
        List<string> swept = [];
        foreach (string dir in Directory.EnumerateDirectories(root))
        {
            string statusPath = Path.Combine(dir, "status.json");
            if (!File.Exists(statusPath)) { continue; }
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(statusPath));
                JsonElement status = document.RootElement;
                if (status.ValueKind != JsonValueKind.Object
                    || !status.TryGetProperty("state", out JsonElement state)
                    || state.ValueKind != JsonValueKind.String
                    || state.GetString() != "running"
                    || !status.TryGetProperty("updated_at", out JsonElement updatedEl)
                    || updatedEl.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(updatedEl.GetString(), out DateTimeOffset updated))
                {
                    continue;
                }
                bool stale = DateTimeOffset.Now - updated >= StaleAfter;
                if (!stale) { continue; }
                bool hasPid = status.TryGetProperty("pid", out JsonElement pidEl)
                    && pidEl.ValueKind == JsonValueKind.Number;
                // 旧版status无pid字段，supervisor早已不存在，退化为纯心跳判定
                bool orphan = !hasPid || !ProcessAlive(pidEl.GetInt32());
                if (!orphan) { continue; }
                string pidText = hasPid ? pidEl.GetInt32().ToString() : "unknown";
                status.TryGetProperty("plan", out JsonElement planEl);
                status.TryGetProperty("items_done", out JsonElement itemsEl);
                status.TryGetProperty("rounds", out JsonElement roundsEl);
                WriteStatus(dir, "terminated",
                    planEl.ValueKind == JsonValueKind.String ? planEl.GetString() ?? "" : "",
                    null, "orphaned_supervisor", null,
                    itemsEl.ValueKind == JsonValueKind.Number ? itemsEl.GetInt32() : 0,
                    roundsEl.ValueKind == JsonValueKind.Number ? roundsEl.GetInt32() : 0);
                swept.Add($"{Path.GetFileName(dir)} pid={pidText} last_updated={updated:O}");
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
            }
        }
        return swept;
    }

    private static bool ProcessAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // 断点清理:成功收尾或新循环开始时抹掉旧断点,失败不可删
    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) { File.Delete(path); } }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Quote(string value) => value.Replace("'", "''");

    // 资源落盘失败不应中断job主流程
    private static void TryWritePerf(string jobDir, IReadOnlyList<ResourceSample> samples)
    {
        try { WritePerf(jobDir, samples); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // 资源采样落盘：把各轮快照累积写入perf.json，原子替换避免读到半截
    internal static void WritePerf(string jobDir, IReadOnlyList<ResourceSample> samples)
    {
        string path = Path.Combine(jobDir, "perf.json");
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("job_id", Path.GetFileName(jobDir));
            writer.WriteString("updated_at", DateTimeOffset.Now.ToString("O"));
            writer.WriteNumber("rounds", samples.Count);
            double totalCpu = 0;
            double peakMb = 0;
            double totalWall = 0;
            writer.WriteStartArray("rounds_samples");
            foreach (ResourceSample sample in samples)
            {
                writer.WriteStartObject();
                writer.WriteNumber("cpu_seconds", Math.Round(sample.CpuSeconds, 3));
                writer.WriteNumber("peak_working_set_mb", Math.Round(sample.PeakWorkingSetMb, 1));
                writer.WriteNumber("wall_seconds", Math.Round(sample.WallSeconds, 1));
                writer.WriteNumber("samples", sample.Samples);
                writer.WriteEndObject();
                totalCpu += sample.CpuSeconds;
                totalWall += sample.WallSeconds;
                if (sample.PeakWorkingSetMb > peakMb) { peakMb = sample.PeakWorkingSetMb; }
            }
            writer.WriteEndArray();
            writer.WriteNumber("total_cpu_seconds", Math.Round(totalCpu, 3));
            writer.WriteNumber("peak_working_set_mb", Math.Round(peakMb, 1));
            writer.WriteNumber("total_wall_seconds", Math.Round(totalWall, 1));
            writer.WriteEndObject();
        }
        File.Move(temp, path, true);
    }

    // critic预算计数:审计jsonl一行=一次补丁,历史尝试跨supervisor重启仍可累计
    internal static int CountCriticAttempts(string jobDir)
    {
        try
        {
            string path = Path.Combine(jobDir, "critic-audit.jsonl");
            return File.Exists(path) ? File.ReadLines(path).Count(line => !string.IsNullOrWhiteSpace(line)) : 0;
        }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    private static void WriteStatus(
        string jobDir, string state, string plan, int? exitCode, string? error, string? outputTail,
        int itemsDone, int rounds)
    {
        string path = Path.Combine(jobDir, "status.json");
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("job_id", Path.GetFileName(jobDir));
            writer.WriteString("state", state);
            writer.WriteString("plan", plan);
            writer.WriteString("updated_at", DateTimeOffset.Now.ToString("O"));
            // pid为最后写入者，running态即supervisor进程，供孤儿清扫判活
            writer.WriteNumber("pid", Environment.ProcessId);
            writer.WriteNumber("items_done", itemsDone);
            writer.WriteNumber("rounds", rounds);
            if (exitCode is not null) { writer.WriteNumber("exit_code", exitCode.Value); }
            if (error is not null) { writer.WriteString("error", error); }
            if (outputTail is not null) { writer.WriteString("output_tail", outputTail); }
            writer.WriteEndObject();
        }
        File.Move(temp, path, true);
    }
}
