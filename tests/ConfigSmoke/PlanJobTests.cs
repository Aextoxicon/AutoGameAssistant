using System.Text.Json;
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
}
