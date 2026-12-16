using AutoGameAssistant.Core.Mcp;

namespace AutoGameAssistant.Tests;

// 断点:hash稳定、save/load往返、plan改动后旧hash作废
public class CheckpointTests
{
    [Fact]
    public void Hash_IsStable_AndChangesWithPlan()
    {
        string a = "{\"pages\":{}}";
        string b = "{\"pages\":{}, \"x\":1}";
        string ha = PlanCheckpoint.Hash(a);
        Assert.Equal(64, ha.Length);
        Assert.Equal(ha, PlanCheckpoint.Hash(a));
        Assert.NotEqual(ha, PlanCheckpoint.Hash(b));
    }

    [Fact]
    public void SaveLoad_RoundTrips_AllFields()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aga-cp-{Guid.NewGuid():N}.json");
        try
        {
            var cp = new PlanCheckpoint("hash123", "loop.steps", 4, 7, "event_list", "2026-12-17T00:00:00+08:00");
            cp.Save(path);

            PlanCheckpoint? loaded = PlanCheckpoint.Load(path);
            Assert.NotNull(loaded);
            Assert.Equal("hash123", loaded!.PlanHash);
            Assert.Equal("loop.steps", loaded.Section);
            Assert.Equal(4, loaded.StepIndex);
            Assert.Equal(7, loaded.Iteration);
            Assert.Equal("event_list", loaded.Page);
        }
        finally
        {
            if (File.Exists(path)) { File.Delete(path); }
        }
    }

    [Fact]
    public void Load_ReturnsNull_OnMissingOrCorruptOrUnknownSection()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"aga-cp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(PlanCheckpoint.Load(Path.Combine(dir, "none.json")));

            string bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{ not json }");
            Assert.Null(PlanCheckpoint.Load(bad));

            string unknown = Path.Combine(dir, "unknown.json");
            File.WriteAllText(unknown, "{\"plan_hash\":\"h\",\"section\":\"bogus\"}");
            Assert.Null(PlanCheckpoint.Load(unknown));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Load_ClampsIteration_ToAtLeastOne()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aga-cp-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{\"plan_hash\":\"h\",\"section\":\"start_steps\",\"iteration\":0}");
            PlanCheckpoint? loaded = PlanCheckpoint.Load(path);
            Assert.NotNull(loaded);
            Assert.Equal(1, loaded!.Iteration);
        }
        finally
        {
            if (File.Exists(path)) { File.Delete(path); }
        }
    }
}
