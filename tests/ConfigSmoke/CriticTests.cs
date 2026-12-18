using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Mcp;

namespace AutoGameAssistant.Tests;

// critic现场包:字段往返、信息隔离字段集、预算计数
public class CriticTests
{
    [Fact]
    public void CriticRequest_SaveLoad_RoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aga-critic-{Guid.NewGuid():N}.json");
        try
        {
            var req = new CriticRequest(
                2, "config/x.plan.json", 69, "loop.steps[3] click: 超时 @page:list circuit_break",
                "loop.steps", 3, 5, "list",
                [new AgentOcrLine("领取", 0.95, 10, 20, 30, 12)],
                "build/f.bmp", "", ["click", "wait"], "请诊断失败步骤");
            req.Save(path);

            CriticRequest? loaded = CriticRequest.Load(path);
            Assert.NotNull(loaded);
            Assert.Equal(2, loaded!.Attempt);
            Assert.Equal("config/x.plan.json", loaded.PlanPath);
            Assert.Equal(69, loaded.ExitCode);
            Assert.Equal("loop.steps[3] click: 超时 @page:list circuit_break", loaded.Error);
            Assert.Equal("loop.steps", loaded.Path);
            Assert.Equal(3, loaded.StepIndex);
            Assert.Equal(5, loaded.Iteration);
            Assert.Equal("list", loaded.Page);
            Assert.Single(loaded.OcrLines);
            Assert.Equal("领取", loaded.OcrLines[0].Text);
            Assert.Equal("click,wait", string.Join(",", loaded.PriorSteps));
            Assert.Equal("请诊断失败步骤", loaded.Instruction);
        }
        finally
        {
            if (File.Exists(path)) { File.Delete(path); }
        }
    }

    [Fact]
    public void CriticRequest_SavedJson_HasNoPlanBodyOrChainOfThought()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aga-critic-{Guid.NewGuid():N}.json");
        try
        {
            var req = new CriticRequest(1, "", 70, "挂起", "start_steps", 0, 1, "",
                [], "", "", [], "");
            req.Save(path);
            string json = File.ReadAllText(path);
            // 信息隔离:只含约定字段,不得回灌plan全文/思维链/ground truth字段
            Assert.DoesNotContain("\"pages\"", json);
            Assert.DoesNotContain("\"steps\"", json);
            Assert.DoesNotContain("chain", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ground_truth", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"exit_code\"", json);
            Assert.Contains("\"ocr_lines\"", json);
        }
        finally
        {
            if (File.Exists(path)) { File.Delete(path); }
        }
    }

    [Fact]
    public void CountCriticAttempts_CountsNonEmptyAuditLines()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"aga-critic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Equal(0, PlanJob.CountCriticAttempts(dir));
            string audit = Path.Combine(dir, "critic-audit.jsonl");
            File.WriteAllLines(audit, ["{\"diagnosis\":\"a\"}", "", "{\"diagnosis\":\"b\"}"]);
            Assert.Equal(2, PlanJob.CountCriticAttempts(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
