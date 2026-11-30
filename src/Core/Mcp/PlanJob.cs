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
    public static PlanJobStart Prepare(string planPath, string? jobRoot = null)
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
        WriteStatus(jobDir, "prepared", fullPlan, null, null, null);

        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位 aga.exe");
        string launch = $"& '{Quote(executable)}' --supervise-plan '{Quote(fullPlan)}' --job-dir '{Quote(jobDir)}'; exit $LASTEXITCODE";
        return new PlanJobStart(jobId, statusPath, logPath, launch);
    }

    public static int Supervise(string planPath, string jobDir)
    {
        string fullPlan = Path.GetFullPath(planPath);
        string fullJobDir = Path.GetFullPath(jobDir);
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位 aga.exe");
        WriteStatus(fullJobDir, "running", fullPlan, null, null, null);

        using var log = new StreamWriter(Path.Combine(fullJobDir, "output.log"), true) { AutoFlush = true };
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
        child.OutputDataReceived += (_, e) => WriteLine(log, e.Data);
        child.ErrorDataReceived += (_, e) => WriteLine(log, e.Data);
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            try { if (!child.HasExited) { child.Kill(entireProcessTree: true); } }
            catch (InvalidOperationException) { }
        };

        try
        {
            child.Start();
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            child.WaitForExit();
            int exitCode = child.ExitCode;
            if (exitCode == 0)
            {
                WriteStatus(fullJobDir, "succeeded", fullPlan, exitCode, null, null);
                Console.WriteLine("AGA job succeeded; status file is final. Supervisor stays resident to keep DSH silent.");
                Thread.Sleep(Timeout.Infinite);
                return 0;
            }

            string error = Tail(Path.Combine(fullJobDir, "output.log"));
            WriteStatus(fullJobDir, "needs_help", fullPlan, exitCode, null, error);
            Console.Error.WriteLine($"AGA job needs help (exit {exitCode}). Read {Path.Combine(fullJobDir, "status.json")}");
            return exitCode;
        }
        catch (Exception error)
        {
            string message = error.ToString();
            WriteStatus(fullJobDir, "needs_help", fullPlan, null, message, null);
            Console.Error.WriteLine($"AGA supervisor failed: {message}");
            return 70;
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
        string jobDir, string state, string plan, int? exitCode, string? error, string? outputTail)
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
            if (exitCode is not null) { writer.WriteNumber("exit_code", exitCode.Value); }
            if (error is not null) { writer.WriteString("error", error); }
            if (outputTail is not null) { writer.WriteString("output_tail", outputTail); }
            writer.WriteEndObject();
        }
        File.Move(temp, path, true);
    }
}
