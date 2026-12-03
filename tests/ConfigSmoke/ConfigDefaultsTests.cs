using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Tests;

// 源生成把init属性当构造参数，缺失会填default
public class ConfigDefaultsTests
{
    private const string Minimal = """
    {
      "coordinate_table": {
        "sentinels": [{ "id": "s1", "roi_ref": "r1", "hsv_min": [0, 0, 0], "hsv_max": [1, 1, 1] }]
      },
      "action": {
        "verbs": [{ "id": "v1" }]
      }
    }
    """;

    [Fact]
    public void MissingKeys_FallBackToDeclaredDefaults()
    {
        GameConfig cfg = AgaJson.ParseConfig(Minimal)!;

        Assert.NotNull(cfg.Meta);
        Assert.Equal("zh-Hans", cfg.CoordinateTable.Ocr.Lang);
        Assert.Equal(0.01, cfg.CoordinateTable.Sentinels[0].MinRatio);
        Assert.Equal(3, cfg.FailurePolicy.Escalation.ConsecutiveGapThreshold);
        Assert.Equal("suspend", cfg.Action.OnWarn);
        Assert.Equal(50, cfg.Action.KeyIntervalMs);
        Assert.Equal(400, cfg.Action.CooldownMs);
        Assert.Equal(400, cfg.Action.CooldownJitterMs);
        Assert.Equal(1, cfg.Action.Verbs[0].Burst);
        Assert.Null(cfg.Action.Verbs[0].CooldownMs);
        Assert.Null(cfg.Action.Verbs[0].CooldownJitterMs);
        Assert.Null(cfg.Action.Verbs[0].KeyIntervalMs);
    }

    [Fact]
    public void Template_DeclaresDirectionVerbs()
    {
        GameConfig template = AgaJson.ParseConfig(File.ReadAllText(TestPaths.Template))!;

        foreach (string verb in new[] { "left", "right", "up", "down" })
        {
            Assert.True(template.CoordinateTable.KeyMap.ContainsKey(verb), $"key_map 缺少 {verb}");
            Assert.Contains(template.Action.Verbs, x => x.Id == verb);
        }
    }

    [Fact]
    public void BranchWithoutDo_DefaultsToEmpty()
    {
        const string json = """
        {
          "loop": [
            { "id": "l1", "branches": [{ "when": "else", "next": "same_loop" }] }
          ]
        }
        """;

        GameConfig cfg = AgaJson.ParseConfig(json)!;

        Assert.Equal("", cfg.Loop[0].Branches[0].Do);
    }

    [Fact]
    public void ExplicitPerVerbValues_OverrideInherited()
    {
        const string json = """
        {
          "action": {
            "verbs": [
              { "id": "v1", "burst": 2, "key_interval_ms": 80, "cooldown_ms": 0 }
            ]
          }
        }
        """;

        GameConfig cfg = AgaJson.ParseConfig(json)!;
        VerbDef verb = cfg.Action.Verbs[0];

        Assert.Equal(2, verb.Burst);
        Assert.Equal(80, verb.KeyIntervalMs);
        Assert.Equal(0, verb.CooldownMs);
        // 只写cooldown_ms时jitter不再继承action层，按0处理即彻底关闭冷却
        Assert.Null(verb.CooldownJitterMs);
    }
}
