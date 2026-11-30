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
        ValidateSteps(plan.StartSteps, plan.Pages, "start_steps", errors, false);
        ValidateGlobalClicks(plan, errors);
        ValidateGlobalKeys(plan, errors);
        if (plan.Loop is not null)
        {
            if (!plan.Pages.ContainsKey(plan.Loop.Page)) { errors.Add($"loop.page 不存在: {plan.Loop.Page}"); }
            if (plan.Loop.MaxIterations is < 1 or > 200) { errors.Add("loop.max_iterations 必须在 1~200"); }
            if (plan.Loop.AdvanceSteps.Count == 0 && string.IsNullOrWhiteSpace(plan.Loop.NextKey))
            {
                errors.Add("loop.next_key 不能为空，或提供 loop.advance_steps");
            }
            if (plan.Loop.ReturnToStart && string.IsNullOrWhiteSpace(plan.Loop.BackKey))
            {
                errors.Add("loop.back_key 不能为空");
            }
            ValidateSteps(plan.Loop.Steps, plan.Pages, "loop.steps", errors, true);
            ValidateSteps(plan.Loop.AdvanceSteps, plan.Pages, "loop.advance_steps", errors, false, false);
        }
        return errors.Count > 0 ? PageActionCompileResult.Fail(errors) : new PageActionCompileResult(true, plan, []);
    }

    private static void ValidateGlobalClicks(PageActionPlan plan, List<string> errors)
    {
        for (int i = 0; i < plan.GlobalClicks.Count; i++)
        {
            GlobalClickRule rule = plan.GlobalClicks[i];
            string at = $"global_clicks[{i}]";
            if (rule.Anchors.Count == 0 || rule.Anchors.Any(string.IsNullOrWhiteSpace))
            {
                errors.Add($"{at} 至少需要一个非空 anchor");
            }
            if (rule.RegionPct is { Length: not 4 })
            {
                errors.Add($"{at}.region_pct 必须是 [x,y,w,h]");
            }
            else if (rule.RegionPct is { } r
                && (r.Any(v => v is < 0 or > 1) || r[2] <= 0 || r[3] <= 0 || r[0] + r[2] > 1 || r[1] + r[3] > 1))
            {
                errors.Add($"{at}.region_pct 坐标需在 0~1 且矩形不越界");
            }
            if (rule.CooldownMs is < 0 or > 600000)
            {
                errors.Add($"{at}.cooldown_ms 必须在 0~600000");
            }
            foreach (string page in rule.ExcludePages)
            {
                if (!plan.Pages.ContainsKey(page)) { errors.Add($"{at}.exclude_pages 页面不存在: {page}"); }
            }
        }
    }

    private static void ValidateGlobalKeys(PageActionPlan plan, List<string> errors)
    {
        for (int i = 0; i < plan.GlobalKeys.Count; i++)
        {
            GlobalKeyRule rule = plan.GlobalKeys[i];
            string at = $"global_keys[{i}]";
            if (rule.Anchors.Count == 0 || rule.Anchors.Any(string.IsNullOrWhiteSpace))
            {
                errors.Add($"{at} 至少需要一个非空 anchor");
            }
            if (string.IsNullOrWhiteSpace(rule.Key)) { errors.Add($"{at} 缺少 key"); }
            if (rule.CooldownMs is < 0 or > 600000)
            {
                errors.Add($"{at}.cooldown_ms 必须在 0~600000");
            }
            if (rule.RegionPct is { Length: not 4 })
            {
                errors.Add($"{at}.region_pct 必须是 [x,y,w,h]");
            }
            else if (rule.RegionPct is { } r
                && (r.Any(v => v is < 0 or > 1) || r[2] <= 0 || r[3] <= 0 || r[0] + r[2] > 1 || r[1] + r[3] > 1))
            {
                errors.Add($"{at}.region_pct 坐标需在 0~1 且矩形不越界");
            }
            foreach (string page in rule.ExcludePages)
            {
                if (!plan.Pages.ContainsKey(page)) { errors.Add($"{at}.exclude_pages 页面不存在: {page}"); }
            }
        }
    }

    private static void ValidateSteps(
        List<PageActionStep> steps,
        IReadOnlyDictionary<string, PageActionPage> pages,
        string path,
        List<string> errors,
        bool allowSkipIteration,
        bool allowStop = true)
    {
        for (int i = 0; i < steps.Count; i++)
        {
            PageActionStep step = steps[i];
            string at = $"{path}[{i}]";
            if (step.Action is not ("click" or "click_any" or "click_at" or "press" or "back" or "next" or "wait" or "stop_if" or "skip_iteration_if"))
            {
                errors.Add($"{at}.action 不支持: {step.Action}");
            }
            if (step.Action == "stop_if" && !allowStop)
            {
                errors.Add($"{at}.stop_if 不能放在 advance_steps");
            }
            if (step.Action == "skip_iteration_if" && !allowSkipIteration)
            {
                errors.Add($"{at}.skip_iteration_if 只能放在 loop.steps");
            }
            if ((step.Action == "stop_if" || step.Action == "skip_iteration_if")
                && string.IsNullOrWhiteSpace(step.Anchor)
                && (step.Anchors.Count == 0 || step.Anchors.Any(string.IsNullOrWhiteSpace)))
            {
                errors.Add($"{at} 缺少 anchor 或 anchors");
            }
            if (step.Action == "skip_iteration_if" && string.IsNullOrWhiteSpace(step.ReturnPage))
            {
                errors.Add($"{at} 缺少 return_page");
            }
            if (step.Action == "click_at")
            {
                if (step.AtPct is not { Length: 2 })
                {
                    errors.Add($"{at} 缺少 at_pct 或长度不为2");
                }
                else if (step.AtPct.Any(v => v is < 0 or > 1))
                {
                    errors.Add($"{at}.at_pct 坐标必须在 0~1");
                }
            }
            if (step.BackPct is { Length: not 2 })
            {
                errors.Add($"{at}.back_pct 必须是两个坐标");
            }
            else if (step.BackPct is { } back && back.Any(v => v is < 0 or > 1))
            {
                errors.Add($"{at}.back_pct 坐标必须在 0~1");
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
            foreach (string page in step.SkipIfPages)
            {
                if (!pages.ContainsKey(page)) { errors.Add($"{at}.skip_if_pages 页面不存在: {page}"); }
            }
            if (step.ReturnPage is not null && !pages.ContainsKey(step.ReturnPage))
            {
                errors.Add($"{at}.return_page 页面不存在: {step.ReturnPage}");
            }
            if (step.Selection is not ("unique" or "first" or "center"))
            {
                errors.Add($"{at}.selection 不支持: {step.Selection}");
            }
            if (step.DoublePress && step.Action is not ("press" or "next"))
            {
                errors.Add($"{at}.double_press 仅支持 press/next");
            }
            if (step.PressGapMs is < 0 or > 10000)
            {
                errors.Add($"{at}.press_gap_ms 必须在 0~10000");
            }
            if (step.IntervalMs is < 0 or > 10000)
            {
                errors.Add($"{at}.interval_ms 必须在 0~10000");
            }
            if (step.TimeoutMs is < 0 or > 600000)
            {
                errors.Add($"{at}.timeout_ms 必须在 0~600000");
            }
            if (step.IntervalMs > 0)
            {
                if (step.Action is not ("press" or "next")) { errors.Add($"{at}.interval_ms 仅支持 press/next"); }
                if (step.Expect is null) { errors.Add($"{at}.interval_ms 需要配合 expect"); }
            }
        }
    }
}
