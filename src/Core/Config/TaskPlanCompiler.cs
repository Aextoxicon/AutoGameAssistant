using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Core.Config;

public sealed record PlanCompileResult(
    bool Success,
    TaskPlan? Plan,
    IReadOnlyList<string> Errors)
{
    public static PlanCompileResult Fail(IReadOnlyList<string> errors) => new(false, null, errors);
}

public sealed record PlanAnchorHit(string Text, double[] Pct);

public static class TaskPlanCompiler
{
    public static PlanCompileResult Compile(string json)
    {
        TaskPlan? plan;
        try
        {
            plan = AgaJson.ParseTaskPlan(json);
        }
        catch (JsonException e)
        {
            return PlanCompileResult.Fail([$"plan JSON 无法解析: {e.Message}"]);
        }

        if (plan is null) { return PlanCompileResult.Fail(["plan 不能为空"]); }
        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(plan.Window)) { errors.Add("plan.window 不能为空"); }
        if (string.IsNullOrWhiteSpace(plan.NextKey)) { errors.Add("plan.next_key 不能为空"); }
        if (string.IsNullOrWhiteSpace(plan.BackKey)) { errors.Add("plan.back_key 不能为空"); }
        if (plan.ClaimAnchors.Count == 0 || plan.ClaimAnchors.Any(string.IsNullOrWhiteSpace))
        {
            errors.Add("plan.claim_anchors 至少需要一个非空锚点");
        }
        if (plan.MaxCards is < 1 or > 100) { errors.Add("plan.max_cards 必须在 1~100"); }
        if (plan.StopAfterSame is < 0 or > 10) { errors.Add("plan.stop_after_same 必须在 0~10"); }
        return errors.Count > 0 ? PlanCompileResult.Fail(errors) : new PlanCompileResult(true, plan, []);
    }

    public static string Title(IReadOnlyList<OcrLine> lines, int width, int height) =>
        lines.Where(x => x.Box.Y / height >= 0.17 && x.Box.Y / height <= 0.23 && x.Box.X / width < 0.5)
            .OrderBy(x => x.Box.Y)
            .Select(x => x.Text)
            .FirstOrDefault() ?? "";

    public static string Fingerprint(IReadOnlyList<OcrLine> lines, int width, int height)
    {
        IEnumerable<OcrLine> title = lines.Where(x =>
            x.Box.Y / height >= 0.17 && x.Box.Y / height <= 0.23 && x.Box.X / width < 0.5);
        IEnumerable<OcrLine> source = title.Any() ? title : lines;
        return TextNormalizer.Fold(string.Concat(source.Select(x => x.Text)));
    }

    public static IReadOnlyList<PlanAnchorHit> FindClaims(
        IReadOnlyList<OcrLine> lines,
        IReadOnlyList<string> anchors,
        int width,
        int height)
    {
        string[] folded = [.. anchors.Select(TextNormalizer.Fold)];
        List<PlanAnchorHit> hits = [];
        foreach (OcrLine line in lines)
        {
            double centerX = line.Box.CenterX / width;
            if (centerX is < 0.42 or > 0.58) { continue; }
            string text = TextNormalizer.Fold(line.Text);
            if (folded.Any(x => x.Length > 0 && text.Contains(x, StringComparison.Ordinal)))
            {
                hits.Add(new PlanAnchorHit(line.Text, line.Box.ToPct(width, height)));
            }
        }
        return hits;
    }
}
