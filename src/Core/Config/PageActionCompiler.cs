using System.Text.Json;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public sealed record PageActionCompileResult(
    bool Success,
    PageActionPlan? Plan,
    IReadOnlyList<string> Errors)
{
    public static PageActionCompileResult Fail(IReadOnlyList<string> errors) => new(false, null, errors);
}

public static class PageActionCompiler
{
    public static PageActionCompileResult Compile(string json)
    {
        PageActionPlan? plan;
        try
        {
            plan = AgaJson.ParsePageActionPlan(json);
        }
        catch (JsonException e)
        {
            return PageActionCompileResult.Fail([$"page-action plan JSON 无法解析: {e.Message}"]);
        }
        if (plan is null) { return PageActionCompileResult.Fail(["page-action plan 不能为空"]); }

        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(plan.Window)) { errors.Add("window 不能为空"); }
        if (plan.Pages.Count == 0) { errors.Add("pages 不能为空"); }
        foreach ((string id, PageActionPage page) in plan.Pages)
        {
            if (string.IsNullOrWhiteSpace(id)) { errors.Add("pages 存在空 id"); }
            if (page.Anchors.Count == 0 || page.Anchors.Any(string.IsNullOrWhiteSpace))
            {
                errors.Add($"pages/{id} 至少需要一个非空锚点");
            }
            if (page.IdentityPct is { Length: not 4 })
            {
                errors.Add($"pages/{id}.identity_pct 必须是 [x,y,w,h]");
            }
        }
        ValidateSteps(plan.StartSteps, plan.Pages, "start_steps", errors);
        if (plan.Loop is not null)
        {
            if (!plan.Pages.ContainsKey(plan.Loop.Page)) { errors.Add($"loop.page 不存在: {plan.Loop.Page}"); }
            if (plan.Loop.MaxIterations is < 1 or > 200) { errors.Add("loop.max_iterations 必须在 1~200"); }
            if (string.IsNullOrWhiteSpace(plan.Loop.NextKey) || string.IsNullOrWhiteSpace(plan.Loop.BackKey))
            {
                errors.Add("loop.next_key 与 loop.back_key 不能为空");
            }
            ValidateSteps(plan.Loop.Steps, plan.Pages, "loop.steps", errors);
        }
        return errors.Count > 0 ? PageActionCompileResult.Fail(errors) : new PageActionCompileResult(true, plan, []);
    }

    private static void ValidateSteps(
        List<PageActionStep> steps,
        IReadOnlyDictionary<string, PageActionPage> pages,
        string path,
        List<string> errors)
    {
        for (int i = 0; i < steps.Count; i++)
        {
            PageActionStep step = steps[i];
            string at = $"{path}[{i}]";
            if (step.Action is not ("click" or "click_any" or "press" or "back" or "next" or "wait"))
            {
                errors.Add($"{at}.action 不支持: {step.Action}");
            }
            if (step.Action == "click" && string.IsNullOrWhiteSpace(step.Anchor))
            {
                errors.Add($"{at} 缺少 anchor");
            }
            if (step.Action == "click_any" && (step.Anchors.Count == 0 || step.Anchors.Any(string.IsNullOrWhiteSpace)))
            {
                errors.Add($"{at} 缺少 anchors");
            }
            if (step.Action is "press" or "next" && string.IsNullOrWhiteSpace(step.Key))
            {
                errors.Add($"{at} 缺少 key");
            }
            if (step.Expect is not null && !pages.ContainsKey(step.Expect))
            {
                errors.Add($"{at}.expect 页面不存在: {step.Expect}");
            }
            if (step.SkipIfPage is not null && !pages.ContainsKey(step.SkipIfPage))
            {
                errors.Add($"{at}.skip_if_page 页面不存在: {step.SkipIfPage}");
            }
            if (step.Selection is not ("unique" or "first" or "center"))
            {
                errors.Add($"{at}.selection 不支持: {step.Selection}");
            }
        }
    }
}
