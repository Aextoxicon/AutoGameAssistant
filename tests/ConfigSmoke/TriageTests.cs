using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

// 分诊只按确定性判据命中，纯归因不改停机行为
public class TriageTests
{
    private static readonly FailureReport GapReport = new(
        true,
        new FailureTick("consecutive_gap", FailureCategory.Gap, true, 3, "a", "done", State.Warn),
        [new FailureTick("consecutive_gap", FailureCategory.Gap, true, 3, "a", "done", State.Warn)],
        2, 0, []);

    [Fact]
    public void ReplayMismatch_HitsClassA()
    {
        IReadOnlyList<TriageHit> hits = Triage.Classify(ConfigWith(RuleA()), FailureReport.Empty, false);

        TriageHit hit = Assert.Single(hits);
        Assert.Equal(TriageClass.A, hit.Class);
        Assert.Equal(TriageCatalog.ReplaySignal, hit.Signal);
        Assert.Equal(TriageCatalog.FixIrAction, hit.Action);
        Assert.Equal("replay MISMATCH", hit.Evidence);
    }

    [Fact]
    public void ReplayMatch_DoesNotHitClassA()
    {
        IReadOnlyList<TriageHit> hits = Triage.Classify(ConfigWith(RuleA()), FailureReport.Empty, true);

        Assert.Empty(hits);
    }

    [Fact]
    public void GapFailure_HitsClassB()
    {
        IReadOnlyList<TriageHit> hits = Triage.Classify(ConfigWith(RuleB()), GapReport, true);

        TriageHit hit = Assert.Single(hits);
        Assert.Equal(TriageClass.B, hit.Class);
        Assert.Equal(TriageCatalog.CoverageSignal, hit.Signal);
        Assert.Equal(TriageCatalog.GapReviewAction, hit.Action);
        Assert.Equal("gap x2", hit.Evidence);
    }

    [Fact]
    public void FaultOnly_DoesNotHitClassB()
    {
        FailureReport fault = new(
            true,
            new FailureTick("capture_lost", FailureCategory.Fault, false, 1, "a", "", State.Fail),
            [], 0, 0, []);

        Assert.Empty(Triage.Classify(ConfigWith(RuleB()), fault, true));
    }

    [Fact]
    public void BothRules_CanHitTogether()
    {
        IReadOnlyList<TriageHit> hits = Triage.Classify(
            ConfigWith(RuleA(), RuleB()), GapReport, false);

        Assert.Equal(2, hits.Count);
        Assert.Equal(TriageClass.A, hits[0].Class);
        Assert.Equal(TriageClass.B, hits[1].Class);
    }

    [Fact]
    public void UnimplementedClass_IsListedButNeverHit()
    {
        TriageRule ruleC = new()
        {
            Class = TriageClass.C,
            Signal = TriageCatalog.ReplaySignal,
            Action = TriageCatalog.FixIrAction
        };

        Assert.Empty(Triage.Classify(ConfigWith(ruleC), FailureReport.Empty, false));
        Assert.Equal(
            [TriageClass.C],
            Triage.UnimplementedClasses(ConfigWith(ruleC)));
    }

    [Fact]
    public void Validator_RejectsUnknownSignalActionAndDuplicateClass()
    {
        GameConfig config = ConfigWith(
            new TriageRule { Class = TriageClass.A, Signal = "typo_signal", Action = TriageCatalog.FixIrAction },
            new TriageRule { Class = TriageClass.A, Signal = TriageCatalog.ReplaySignal, Action = "typo_action" });

        IReadOnlyList<string> errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, x => x.Contains("未知分诊判据: typo_signal", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("未知处置动作: typo_action", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("重复分诊类别: A", StringComparison.Ordinal));
    }

    [Fact]
    public void GoldenPolicy_IsValidAndBacked()
    {
        GameConfig golden = AgaJson.ParseConfig(File.ReadAllText(FindGolden()))!;

        Assert.Empty(ConfigValidator.Validate(golden));
        Assert.Empty(Triage.UnimplementedClasses(golden));
    }

    private static string FindGolden()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", "game.example.json");
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }
        throw new FileNotFoundException("找不到 config/game.example.json");
    }

    private static TriageRule RuleA() => new()
    {
        Class = TriageClass.A,
        Signal = TriageCatalog.ReplaySignal,
        Action = TriageCatalog.FixIrAction
    };

    private static TriageRule RuleB() => new()
    {
        Class = TriageClass.B,
        Signal = TriageCatalog.CoverageSignal,
        Action = TriageCatalog.GapReviewAction
    };

    private static GameConfig ConfigWith(params TriageRule[] rules) => new()
    {
        FailurePolicy = new FailurePolicy { TriageRules = [.. rules] }
    };
}
