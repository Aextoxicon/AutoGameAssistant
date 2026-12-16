using System.Diagnostics;
using System.Text.Json;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Mcp;

namespace AutoGameAssistant.Tests;

public class PlanJobTests
{
    [Fact]
    public void Prepare_CreatesSilentJobContract()
    {
        string root = TestPaths.TempDir("jobs");
        string plan = Path.Combine(root, "plan.json");
        Directory.CreateDirectory(root);
        File.WriteAllText(plan, """
            {"window":"missing","pages":{"main":{"anchors":["开始"]}},"start_steps":[]}
            """);

        PlanJobStart job = PlanJob.Prepare(plan, root);

        Assert.StartsWith("aga-", job.JobId);
        Assert.True(File.Exists(job.StatusPath));
        Assert.True(File.Exists(job.LogPath));
        Assert.Contains("--supervise-plan", job.LaunchCommand);
        Assert.Contains("run_in_background=true", PlanJob.JobJson(job));
        using JsonDocument status = JsonDocument.Parse(File.ReadAllText(job.StatusPath));
        Assert.Equal("prepared", status.RootElement.GetProperty("state").GetString());
        Assert.Equal(Path.GetFullPath(plan), status.RootElement.GetProperty("plan").GetString());
    }

    [Fact]
    public void Prepare_RejectsInvalidPlanBeforeCreatingJob()
    {
        string root = TestPaths.TempDir("jobs");
        Directory.CreateDirectory(root);
        string plan = Path.Combine(root, "bad.json");
        File.WriteAllText(plan, """{"window":"","pages":{}}""");

        Assert.Throws<InvalidOperationException>(() => PlanJob.Prepare(plan, root));
        Assert.Empty(Directory.GetDirectories(root));
    }

    [Fact]
    public void Prepare_AppendsRepeatControlsToLaunchCommand()
    {
        string root = TestPaths.TempDir("jobs");
        string plan = Path.Combine(root, "plan.json");
        Directory.CreateDirectory(root);
        File.WriteAllText(plan, """
            {"window":"missing","pages":{"main":{"anchors":["开始"]}},"start_steps":[]}
            """);

        PlanJobStart job = PlanJob.Prepare(plan, root, 200, "2026-12-03T06:00:00");

        Assert.Contains("--max-items 200", job.LaunchCommand);
        Assert.Contains("--until", job.LaunchCommand);
    }

    [Fact]
    public void Parse_ReadsSuperviseRepeatOptions()
    {
        CliOptions options = Cli.Parse([
            CliFlags.SupervisePlan, "plan.json",
            CliFlags.JobDir, "jobs",
            CliFlags.MaxItems, "200",
            CliFlags.Until, "2026-12-03T06:00:00"
        ]);

        Assert.Equal(200, options.MaxItems);
        Assert.Equal("2026-12-03T06:00:00", options.Until);
    }

    [Fact]
    public void Parse_SuperviseRepeatOptionsDefaultToNull()
    {
        CliOptions options = Cli.Parse([CliFlags.SupervisePlan, "plan.json", CliFlags.JobDir, "jobs"]);

        Assert.Null(options.MaxItems);
        Assert.Null(options.Until);
    }

    [Fact]
    public void McpJobStart_ReturnsBackgroundLaunchCommand()
    {
        string root = TestPaths.TempDir("jobs");
        string plan = Path.Combine(root, "plan.json");
        Directory.CreateDirectory(root);
        File.WriteAllText(plan, """
            {"window":"missing","pages":{"main":{"anchors":["开始"]}}}
            """);
        string request = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "tools/call",
            @params = new { name = "aga_job_start", arguments = new { plan } }
        });

        string response = McpServer.Handle(request);
        using JsonDocument doc = JsonDocument.Parse(response);
        JsonElement result = doc.RootElement.GetProperty("result");
        Assert.False(result.TryGetProperty("isError", out _));
        string text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        using JsonDocument payload = JsonDocument.Parse(text);
        Assert.Equal("prepared", payload.RootElement.GetProperty("state").GetString());
        Assert.True(File.Exists(payload.RootElement.GetProperty("status_path").GetString()));
    }

    // 永久性退出码直接 needs_help，不进重试循环（supervisord exitcodes 语义）
    [Theory]
    [InlineData(64, true)]
    [InlineData(65, true)]
    [InlineData(66, true)]
    [InlineData(70, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(69, false)]
    public void IsPermanent_ClassifiesExitCodes(int exitCode, bool expected)
    {
        Assert.Equal(expected, PlanJob.IsPermanent(exitCode));
    }

    [Fact]
    public void Prepare_SweepsOnlyOrphanedRunningJobs()
    {
        string root = TestPaths.TempDir("jobs");
        Directory.CreateDirectory(root);
        using Process dead = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true });
        dead.WaitForExit();
        string stale = DateTimeOffset.Now.AddMinutes(-30).ToString("O");
        string freshTime = DateTimeOffset.Now.ToString("O");
        string orphanDir = Path.Combine(root, "aga-orphan");
        string aliveDir = Path.Combine(root, "aga-alive");
        string freshDir = Path.Combine(root, "aga-fresh");
        string doneDir = Path.Combine(root, "aga-done");
        Directory.CreateDirectory(orphanDir);
        Directory.CreateDirectory(aliveDir);
        Directory.CreateDirectory(freshDir);
        Directory.CreateDirectory(doneDir);
        File.WriteAllText(Path.Combine(orphanDir, "status.json"),
            $$"""{"job_id":"aga-orphan","state":"running","plan":"p.json","pid":{{dead.Id}},"updated_at":"{{stale}}","items_done":3,"rounds":1}""");
        File.WriteAllText(Path.Combine(aliveDir, "status.json"),
            $$"""{"job_id":"aga-alive","state":"running","plan":"p.json","pid":{{Environment.ProcessId}},"updated_at":"{{stale}}","items_done":1,"rounds":1}""");
        File.WriteAllText(Path.Combine(freshDir, "status.json"),
            $$"""{"job_id":"aga-fresh","state":"running","plan":"p.json","pid":{{dead.Id}},"updated_at":"{{freshTime}}","items_done":0,"rounds":0}""");
        File.WriteAllText(Path.Combine(doneDir, "status.json"),
            $$"""{"job_id":"aga-done","state":"succeeded","plan":"p.json","pid":{{dead.Id}},"updated_at":"{{stale}}","items_done":9,"rounds":2}""");
        string plan = Path.Combine(root, "plan.json");
        File.WriteAllText(plan, """{"window":"missing","pages":{"main":{"anchors":["开始"]}},"start_steps":[]}""");

        PlanJob.Prepare(plan, root);

        using JsonDocument orphan = JsonDocument.Parse(File.ReadAllText(Path.Combine(orphanDir, "status.json")));
        Assert.Equal("terminated", orphan.RootElement.GetProperty("state").GetString());
        Assert.Equal("orphaned_supervisor", orphan.RootElement.GetProperty("error").GetString());
        Assert.Equal(3, orphan.RootElement.GetProperty("items_done").GetInt32());
        using JsonDocument alive = JsonDocument.Parse(File.ReadAllText(Path.Combine(aliveDir, "status.json")));
        Assert.Equal("running", alive.RootElement.GetProperty("state").GetString());
        using JsonDocument fresh = JsonDocument.Parse(File.ReadAllText(Path.Combine(freshDir, "status.json")));
        Assert.Equal("running", fresh.RootElement.GetProperty("state").GetString());
        using JsonDocument done = JsonDocument.Parse(File.ReadAllText(Path.Combine(doneDir, "status.json")));
        Assert.Equal("succeeded", done.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public void Sweep_TreatsPidlessLegacyStatusAsOrphan()
    {
        string root = TestPaths.TempDir("jobs");
        string legacy = Path.Combine(root, "aga-legacy");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "status.json"),
            $$"""{"job_id":"aga-legacy","state":"running","plan":"p.json","updated_at":"{{DateTimeOffset.Now.AddMinutes(-30).ToString("O")}}","items_done":0,"rounds":0}""");

        IReadOnlyList<string> swept = PlanJob.SweepStaleJobs(root);

        Assert.Single(swept);
        using JsonDocument status = JsonDocument.Parse(File.ReadAllText(Path.Combine(legacy, "status.json")));
        Assert.Equal("terminated", status.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public void Parse_ReadsSweepJobs()
    {
        CliOptions withDir = Cli.Parse([CliFlags.SweepJobs, "jobs"]);
        Assert.Equal("jobs", withDir.SweepJobsPath);
        CliOptions withoutDir = Cli.Parse([CliFlags.SweepJobs]);
        Assert.Equal("", withoutDir.SweepJobsPath);
    }

    [Fact]
    public void WritePerf_WritesAggregatedResourceSamples()
    {
        string jobDir = TestPaths.TempDir("perf-job");
        Directory.CreateDirectory(jobDir);
        var samples = new List<ResourceSample>
        {
            new(12.3456, 310.37, 125.4, 120),
            new(3.2004, 425.82, 40.6, 40),
        };

        PlanJob.WritePerf(jobDir, samples);

        string path = Path.Combine(jobDir, "perf.json");
        Assert.True(File.Exists(path));
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        Assert.Equal(Path.GetFileName(jobDir), root.GetProperty("job_id").GetString());
        Assert.Equal(2, root.GetProperty("rounds").GetInt32());
        Assert.Equal(15.546, root.GetProperty("total_cpu_seconds").GetDouble());
        Assert.Equal(425.8, root.GetProperty("peak_working_set_mb").GetDouble());
        Assert.Equal(166.0, root.GetProperty("total_wall_seconds").GetDouble());
        JsonElement rounds = root.GetProperty("rounds_samples");
        Assert.Equal(2, rounds.GetArrayLength());
        Assert.Equal(12.346, rounds[0].GetProperty("cpu_seconds").GetDouble());
        Assert.Equal(120, rounds[0].GetProperty("samples").GetInt32());
    }

    [Fact]
    public void WritePerf_EmptySamples_WritesZeroTotals()
    {
        string jobDir = TestPaths.TempDir("perf-empty");
        Directory.CreateDirectory(jobDir);

        PlanJob.WritePerf(jobDir, []);

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(jobDir, "perf.json")));
        JsonElement root = doc.RootElement;
        Assert.Equal(0, root.GetProperty("rounds").GetInt32());
        Assert.Equal(0, root.GetProperty("total_cpu_seconds").GetDouble());
        Assert.Equal(0, root.GetProperty("total_wall_seconds").GetDouble());
        Assert.Empty(root.GetProperty("rounds_samples").EnumerateArray());
    }
}
