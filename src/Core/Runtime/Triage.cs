using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 分诊只做归因打标，不改停机行为，判据全部确定性，零模型
public static class Triage
{
    public static IReadOnlyList<TriageHit> Classify(
        GameConfig config, FailureReport report, bool replayOk)
    {
        List<TriageHit> hits = [];
        foreach (TriageRule rule in config.FailurePolicy.TriageRules)
        {
            if (!TriageCatalog.ImplementedClasses.Contains(rule.Class)) { continue; }
            string? evidence = rule.Signal switch
            {
                TriageCatalog.ReplaySignal when !replayOk => "replay MISMATCH",
                TriageCatalog.CoverageSignal when HasGap(report) => $"gap x{report.Gaps}",
                _ => null
            };
            if (evidence is not null)
            {
                hits.Add(new TriageHit(rule.Class, rule.Signal, rule.Action, evidence));
            }
        }
        return hits;
    }

    // C-E无判据实现，配了也只告警不硬拒，避免拦截将来扩展
    public static IReadOnlyList<TriageClass> UnimplementedClasses(GameConfig config) =>
        config.FailurePolicy.TriageRules
            .Select(r => r.Class)
            .Where(c => !TriageCatalog.ImplementedClasses.Contains(c))
            .Distinct()
            .ToArray();

    private static bool HasGap(FailureReport report) =>
        report.Failures.Any(f => f.Category == FailureCategory.Gap);
}
