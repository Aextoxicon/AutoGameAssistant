using System.Text;
using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Runtime;
using AutoGameAssistant.Tooling;
using AutoGameAssistant.Tooling.Exec.Vlm;

namespace AutoGameAssistant.Tests;

public class DependencyTests
{
    [Fact]
    public void Catalog_Covers_ThreeProcessBoundaries_And_P0IsReal()
    {
        // 三个进程边界各有关键依赖，而不是模糊的数量下限
        Assert.Contains(DependencyCatalog.Items, x => x.Process == "core");
        Assert.Contains(DependencyCatalog.Items, x => x.Process == "tooling");
        Assert.Contains(DependencyCatalog.Items, x => x.Process == "observer");
        // 关键依赖项必须按 Id+Kind 声明存在，清单是权威表，缺失即失败
        Assert.Contains(DependencyCatalog.Items, x => x.Id == "wgc_capture" && x.Kind == "native_dll");
        Assert.Contains(DependencyCatalog.Items, x => x.Id == "simd_paddleocr" && x.Kind == "pure_code");
        Assert.Contains(DependencyCatalog.Items, x => x.Id == "embedding_index" && x.Kind == "offline_index");
        Assert.Contains(DependencyCatalog.Items, x => x.Id == "send_input" && x.Kind == "os_api");
        Assert.Contains(DependencyCatalog.Items, x => x.Id == "trace_tail" && x.Kind == "bcl_file");
        // Id 全局唯一，重复声明即失败
        Assert.Equal(
            DependencyCatalog.Items.Count,
            DependencyCatalog.Items.Select(x => x.Id).Distinct().Count());
        // 字段完整性与状态合法性
        Assert.All(DependencyCatalog.Items, x => Assert.False(string.IsNullOrWhiteSpace(x.Id)));
        Assert.All(DependencyCatalog.Items, x => Assert.False(string.IsNullOrWhiteSpace(x.Process)));
        Assert.All(DependencyCatalog.Items, x => Assert.False(string.IsNullOrWhiteSpace(x.Kind)));
        Assert.All(DependencyCatalog.Items, x => Assert.Contains(x.Status, new[] { "real", "stub", "planned" }));
        // P0 项必须真实现且归属 core
        Assert.All(DependencyCatalog.Items.Where(x => x.P0), x => Assert.Equal("real", x.Status));
        Assert.All(DependencyCatalog.Items.Where(x => x.P0), x => Assert.Equal("core", x.Process));
    }

    [Fact]
    public void RuntimeProbe_Calls_EachBackend_WithoutSideEffects()
    {
        IReadOnlyList<DependencyCall> calls = DependencyProbe.Runtime();
        Assert.Equal(7, calls.Count);
        Assert.All(calls, x => Assert.Contains(DependencyCatalog.Items, d => d.Id == x.Id));
        Assert.All(calls, x => Assert.Equal(
            DependencyCatalog.Items.Single(d => d.Id == x.Id).Status, x.DeclaredStatus));
        Assert.Contains(calls, x => x.Id == "wgc_capture" && x.DeclaredStatus == "real" && x.ProbeKind == "stub");
        Assert.Equal(4, calls.Count(x => !x.Available));
        Assert.Contains(calls, x => x.Id == "jsonl_trace" && x.Available);
        Assert.Contains(calls, x => x.Id == "recording" && x.Effect == "recorded=1");
        Assert.Contains(calls, x => x.Id == "send_input" && x.Effect == "keyboard+mouse;need_foreground");
    }

    [Fact]
    public void VlmProfile_IsObservationOnly_AndOnDemand()
    {
        VlmProfile profile = VlmProfiles.Qwen3Vl2B;
        Assert.Equal("qwen3-vl-2b", profile.Id);
        Assert.Equal("llama-server", profile.Runtime);
        Assert.Equal("apache-2.0", profile.License);
        Assert.Contains("Q4_K_M", profile.Model);
        Assert.Contains("mmproj", profile.Mmproj);
        Assert.True(profile.OnDemand);
        Assert.True(profile.NoCoords && profile.NoActions && profile.NoVerdict);
        Assert.True(profile.MaxTokens <= 512);
    }

    [Fact]
    public void VlmGap_Produces_Hypothesis_ThatPassesReviewGate()
    {
        var reviewer = new StubVlmGapReviewer(VlmProfiles.Qwen3Vl2B);
        GapReport report = reviewer.Review(new ReviewRequest
        {
            Trigger = "assert_after_fail_x2",
            ObservationOnly = true
        });

        Assert.Equal(ExperienceStatus.Hypothesis, report.Status);
        Assert.True(ReviewGate.Accept(report));
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report, AgaJsonContext.Default.GapReport);
        string text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain((byte)'\n', bytes);
        Assert.Contains("\"no_coords\":true", text);
        Assert.Contains("\"gap_fingerprint\"", text);
    }

    [Fact]
    public void TraceTail_Skips_PartialLine()
    {
        string path = Path.GetTempFileName();
        try
        {
            string line = JsonSerializer.Serialize(
                new TraceEvent { Tick = 1 }, AgaJsonContext.Default.TraceEvent);
            File.WriteAllText(path, line + "\n" + line + "\n" + "{\"tick\":2");

            TailResult result = new JsonlTraceTail(path).ReadAll();
            Assert.Equal(2, result.Events.Count);
            Assert.Equal(1, result.PartialLines);
            Assert.Equal(0, result.InvalidLines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TraceTail_Counts_MalformedLine()
    {
        string path = Path.GetTempFileName();
        try
        {
            string line = JsonSerializer.Serialize(
                new TraceEvent { Tick = 7 }, AgaJsonContext.Default.TraceEvent);
            File.WriteAllText(path, "not-json\n" + line + "\n");

            TailResult result = new JsonlTraceTail(path).ReadAll();
            Assert.Single(result.Events);
            Assert.Equal(7, result.Events[0].Tick);
            Assert.Equal(1, result.InvalidLines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReviewPipeline_Calls_AllToolingStubs()
    {
        string path = Path.GetTempFileName();
        try
        {
            IReadOnlyList<string> lines = ReviewPipeline.Run(path);
            Assert.Contains(lines, x => x.StartsWith("guide_source", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.StartsWith("text_llm", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.StartsWith("local_text_llm", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.StartsWith("trace_tail", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.StartsWith("vlm_gap", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.StartsWith("review_gate", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.Contains("ready=True", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.Contains("reply={\"ok\":true}", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.Contains("stopped=True", StringComparison.Ordinal));
            Assert.Contains(lines, x => x.Contains("accepted=True", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Tooling_DoesNotReference_Core()
    {
        string tooling = File.ReadAllText(FindProject("src/Tooling/Tooling.csproj"));
        string core = File.ReadAllText(FindProject("src/Core/Core.csproj"));
        Assert.DoesNotContain("Core.csproj", tooling);
        Assert.Contains("Contracts.csproj", tooling);
        Assert.DoesNotContain("Tooling.csproj", core);
    }

    [Fact]
    public void Bootstrap_Deps_ReturnsZero() => Assert.Equal(0, Bootstrap.Run(["--deps"]));

    private static string FindProject(string relativePath)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到 " + relativePath);
    }
}
