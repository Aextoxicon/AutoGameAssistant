using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Core.Mcp;

public sealed record PlanJobStart(
    string JobId,
    string StatusPath,
    string LogPath,
    string LaunchCommand);

public static class PlanJob
{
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

    public static int Supervise(string planPath, string jobDir, int? maxItems = null, string? until = null)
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

        using var log = new StreamWriter(Path.Combine(fullJobDir, "output.log"), true) { AutoFlush = true };
        int done = 0;
        int rounds = 0;
        int consecutiveFails = 0;
        while (true)
        {
            rounds++;
            int exitCode = RunOnce(executable, fullPlan, log, out int iterations, out string tail);
            done += iterations;
            consecutiveFails = exitCode == 0 ? 0 : consecutiveFails + 1;
            WriteStatus(fullJobDir, "running", fullPlan, exitCode, null, tail, done, rounds);

            if (!repeat)
            {
                if (exitCode == 0)
                {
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

            bool finished = (maxItems is not null && done >= maxItems.Value)
                || (deadline is not null && DateTime.Now >= deadline.Value)
                || consecutiveFails >= MaxConsecutiveFails;
            if (finished) { break; }
            Thread.Sleep(exitCode == 0 ? 5_000 : 20_000);
        }

        if (consecutiveFails > 0 && done < (maxItems ?? int.MaxValue))
        {
            string error = Tail(Path.Combine(fullJobDir, "output.log"));
            WriteStatus(fullJobDir, "needs_help", fullPlan, 69, error, null, done, rounds);
            Console.Error.WriteLine($"AGA job needs help (consecutive_fails={consecutiveFails}). Read {Path.Combine(fullJobDir, "status.json")}");
            return 69;
        }

        WriteStatus(fullJobDir, "succeeded", fullPlan, 0, null, null, done, rounds);
        Console.WriteLine($"AGA job finished: {done} item(s) in {rounds} round(s).");
        return 0;
    }

    private const int MaxConsecutiveFails = 5;

    private static int RunOnce(string executable, string fullPlan, StreamWriter log, out int iterations, out string tail)
    {
        iterations = 0;
        tail = "";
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
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            child.WaitForExit();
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

    private static string Quote(string value) => value.Replace("'", "''");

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
