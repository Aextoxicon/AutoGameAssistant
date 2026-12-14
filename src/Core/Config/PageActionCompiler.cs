using System.Text.Json;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public sealed record PageActionCompileResult(
    bool Success,
    PageActionPlan? Plan,
    IReadOnlyList<string> Errors)
{
    // lint提醒不拦编译，空数组缺省
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static PageActionCompileResult Fail(IReadOnlyList<string> errors) => new(false, null, errors);
}

public static class PageActionCompiler
{
    public static PageActionCompileResult Compile(string json)
    {
        string resolved;
        try { resolved = GlobalSkillResolver.Resolve(json); }
        catch (Exception e) { return PageActionCompileResult.Fail([$"全局技能资产解析失败: {e.Message}"]); }
        PageActionPlan? plan;
        try
        {
            plan = AgaJson.ParsePageActionPlan(resolved);
        }
        catch (JsonException e)
        {
            return PageActionCompileResult.Fail([$"page-action plan JSON 无法解析: {e.Message}"]);
        }
        if (plan is null) { return PageActionCompileResult.Fail(["page-action plan 不能为空"]); }

        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(plan.Window)) { errors.Add("window 不能为空"); }
        if (plan.ClosePct is not { Length: 2 } || plan.ClosePct.Any(v => v is < 0 or > 1))
        {
            errors.Add("close_pct 必须是 0~1 的两个坐标");
        }
        if (plan.MaxConsecutiveFailures is < 0 or > 100)
        {
            errors.Add("max_consecutive_failures 必须在 0~100");
        }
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
        ValidateGotoFlow(plan.StartSteps, plan.Pages, "start_steps", errors);
        ValidateGlobalClicks(plan, errors);
        ValidateGlobalPixels(plan, errors);
        ValidateGlobalKeys(plan, errors);
        ValidateLabelMap(plan, errors);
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
            ValidateGotoFlow(plan.Loop.Steps, plan.Pages, "loop.steps", errors);
            ValidateGotoFlow(plan.Loop.AdvanceSteps, plan.Pages, "loop.advance_steps", errors);
        }
        List<string> warnings = [];
        Lint(plan, errors, warnings);
        return errors.Count > 0 ? PageActionCompileResult.Fail(errors) : new PageActionCompileResult(true, plan, []) { Warnings = warnings };
    }

    // loop里相邻完全重复的步骤（只允许时序字段不同）是纯赘肉，循环重试本身就覆盖，拒绝执行
    // start_steps只跑一轮，连续相同optional步骤可能是处理叠弹窗的合法写法，降为warning
    private static void Lint(PageActionPlan plan, List<string> errors, List<string> warnings)
    {
        LintSteps(plan.StartSteps, "start_steps", warnings, warnings);
        if (plan.Loop is null) { return; }
        LintSteps(plan.Loop.Steps, "loop.steps", errors, warnings);
        LintSteps(plan.Loop.AdvanceSteps, "loop.advance_steps", errors, warnings);
    }

    private static void LintSteps(IReadOnlyList<PageActionStep> steps, string path, List<string> dupFindings, List<string>? warnings = null)
    {
        string? prev = null;
        for (int i = 0; i < steps.Count; i++)
        {
            PageActionStep step = steps[i];
            string key = StepKey(step)
                + (step.Action == "goto_if" ? $"|{step.GotoIf?.Page}->{step.GotoIf?.Label}" : "")
                + (step.Action == "call_agent" ? $"|{step.Reason}|{step.Prompt}|{step.IncludeSnapshot}|{step.Once}" : "");
            if (step.Action != "wait" && key == prev)
            {
                dupFindings.Add($"{path}[{i}] 与上一步完全相同，重复步骤应删掉靠循环重试");
            }
            prev = key;
            if (warnings is not null && step.Action == "click_at" && step.TimeoutMs > 0 && step.Expect is null && step.ExpectAny.Count == 0)
            {
                warnings.Add($"{path}[{i}] click_at 带 timeout_ms 但没有 expect，超时后无法定位页面");
            }
        }
    }

    private static string StepKey(PageActionStep s) =>
        $"{s.Action}|{s.Anchor}|{string.Join(",", s.Anchors)}|{Arr(s.AtPct)}|{s.Key}|{s.Times}|{s.DoublePress}|{s.Unless}|{s.Expect}|{string.Join(",", s.ExpectAny)}|{string.Join(",", s.TimeoutExpectAny)}|{s.SkipIfPage}|{string.Join(",", s.SkipIfPages)}|{s.Optional}|{s.Dx}|{s.Dy}|{s.Readout?.Pattern}|{s.Readout?.Scale}|{s.ValueMin}|{s.ValueMax}|{Arr(s.ReadoutRoi)}|{Arr(s.FromPct)}|{Arr(s.ToPct)}|{s.Selection}|{s.UntilGone}|{Arr(s.BackPct)}|{s.ReturnPage}";

    private static string Arr(double[]? v) => v is null ? "" : string.Join(",", v);

    private static void ValidateLabelMap(PageActionPlan plan, List<string> errors)
    {
        foreach ((string label, double[] pct) in plan.LabelMap)
        {
            if (string.IsNullOrWhiteSpace(label)) { errors.Add("label_map 存在空标签名"); }
            if (pct is not { Length: 2 } || pct.Any(v => v is < 0 or > 1))
            {
                errors.Add($"label_map/{label} 必须是 0~1 的两个坐标");
            }
        }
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
            if (rule.DelayMs is < 0 or > 600000)
            {
                errors.Add($"{at}.delay_ms 必须在 0~600000");
            }
            foreach (string page in rule.ExcludePages)
            {
                if (!plan.Pages.ContainsKey(page)) { errors.Add($"{at}.exclude_pages 页面不存在: {page}"); }
            }
        }
    }

    private static void ValidateGlobalPixels(PageActionPlan plan, List<string> errors)
    {
        for (int i = 0; i < plan.GlobalPixels.Count; i++)
        {
            GlobalPixelRule rule = plan.GlobalPixels[i];
            string at = $"global_pixels[{i}]";
            if (rule.RegionPct is not { Length: 4 })
            {
                errors.Add($"{at}.region_pct 必须是 [x,y,w,h]");
            }
            else if (rule.RegionPct.Any(v => v is < 0 or > 1)
                || rule.RegionPct[2] <= 0 || rule.RegionPct[3] <= 0
                || rule.RegionPct[0] + rule.RegionPct[2] > 1
                || rule.RegionPct[1] + rule.RegionPct[3] > 1)
            {
                errors.Add($"{at}.region_pct 坐标需在 0~1 且矩形不越界");
            }
            if (rule.HsvMin is not { Length: 3 } || rule.HsvMax is not { Length: 3 })
            {
                errors.Add($"{at}.hsv_min/hsv_max 必须是三元组");
            }
            else if (rule.HsvMin.Concat(rule.HsvMax).Any(v => v < 0 || v > 1))
            {
                errors.Add($"{at}.hsv_min/hsv_max 分量需在 0~1");
            }
            if (rule.MinRatio is < 0 or > 1) { errors.Add($"{at}.min_ratio 必须在 0~1"); }
            if (rule.CooldownMs is < 0 or > 600000) { errors.Add($"{at}.cooldown_ms 必须在 0~600000"); }
            if (!rule.Servo && (rule.AtPct is not { Length: 2 } || rule.AtPct.Any(v => v < 0 || v > 1)))
            {
                errors.Add($"{at}.at_pct 必须是 0~1 的两个坐标");
            }
            if (rule.Servo)
            {
                if (rule.Gain < 0) { errors.Add($"{at}.gain 不能为负"); }
                if (rule.DeadzonePct is < 0 or > 1) { errors.Add($"{at}.deadzone_pct 必须在 0~1"); }
                if (rule.MaxDx is < 1 or > 2000) { errors.Add($"{at}.max_dx 必须在 1~2000"); }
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

    // 控制流校验只在同一列表内进行:goto_if只能跳到本列表内更靠后的label，禁止重复label
    private static void ValidateGotoFlow(
        List<PageActionStep> steps,
        IReadOnlyDictionary<string, PageActionPage> pages,
        string path,
        List<string> errors)
    {
        Dictionary<string, int> labels = new(StringComparer.Ordinal);
        for (int i = 0; i < steps.Count; i++)
        {
            string? label = steps[i].Label;
            if (string.IsNullOrWhiteSpace(label)) { continue; }
            if (labels.ContainsKey(label))
            {
                errors.Add($"{path}[{i}].label 重复: {label}（首次在 [{labels[label]}]）");
            }
            else
            {
                labels[label] = i;
            }
        }
        for (int i = 0; i < steps.Count; i++)
        {
            PageActionStep step = steps[i];
            string at = $"{path}[{i}]";
            if (step.Action != "goto_if")
            {
                if (step.GotoIf is not null) { errors.Add($"{at}.goto_if 只能用于 goto_if 动作"); }
                continue;
            }
            if (step.GotoIf is null)
            {
                errors.Add($"{at} 缺少 goto_if");
                continue;
            }
            if (string.IsNullOrWhiteSpace(step.GotoIf.Page) || !pages.ContainsKey(step.GotoIf.Page))
            {
                errors.Add($"{at}.goto_if.page 页面不存在: {step.GotoIf.Page}");
            }
            if (string.IsNullOrWhiteSpace(step.GotoIf.Label))
            {
                errors.Add($"{at}.goto_if.label 不能为空");
                continue;
            }
            if (!labels.TryGetValue(step.GotoIf.Label, out int target))
            {
                errors.Add($"{at}.goto_if.label 不存在: {step.GotoIf.Label}");
            }
            else if (target <= i)
            {
                errors.Add($"{at}.goto_if 只允许向前跳转: 目标[{target}]不在当前[{i}]之后");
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
            if (step.Action is not ("click" or "click_any" or "click_at" or "click_if" or "close" or "press" or "back" or "next" or "wait" or "stop_if" or "skip_iteration_if" or "drag" or "mouse_move" or "walk_to" or "capture_label" or "click_label" or "click_template" or "turn_until_centered" or "tap_target" or "navigate_to" or "goto_if" or "call_agent"))
            {
                errors.Add($"{at}.action 不支持: {step.Action}");
            }
            // navigate_to用readout只取数值做分支,不要求value_min/value_max断言
            if (step.Readout is not null && step.Action is not "navigate_to")
            {
                if (step.ValueMin is null && step.ValueMax is null)
                {
                    errors.Add($"{at}.readout 需要 value_min 或 value_max");
                }
                if (step.Readout.Scale < 0) { errors.Add($"{at}.readout.scale 不能为负"); }
            }
            if (step.ReadoutRoi is not null)
            {
                if (step.ReadoutRoi.Length != 4 || step.ReadoutRoi.Any(v => v < 0 || v > 1))
                {
                    errors.Add($"{at}.readout_roi 必须是 0~1 的四个值[x,y,w,h]");
                }
                if (step.Readout is null)
                {
                    errors.Add($"{at}.readout_roi 需要配合 readout 使用");
                }
            }
            if (step.Action == "walk_to")
            {
                if (Math.Abs(step.NavGain) is < 0.01 or > 2)
                {
                    errors.Add($"{at}.nav_gain 绝对值必须在 0.01~2");
                }
                if (step.NavTol is < 1 or > 90)
                {
                    errors.Add($"{at}.nav_tol 必须在 1~90");
                }
                if (step.NavTicks is < 1 or > 3000)
                {
                    errors.Add($"{at}.nav_ticks 必须在 1~3000");
                }
                if (step.NavArrivePx is < 0 or > 200)
                {
                    errors.Add($"{at}.nav_arrive_px 必须在 0~200");
                }
                if (step.NavStallTicks is < 2 or > 200)
                {
                    errors.Add($"{at}.nav_stall_ticks 必须在 2~200");
                }
                if (step.NavHoldMs is < 50 or > 5000)
                {
                    errors.Add($"{at}.nav_hold_ms 必须在 50~5000");
                }
            }
            if (step.Action == "navigate_to")
            {
                if (step.DistanceRoi is not { Length: 4 } || step.DistanceRoi.Any(v => v < 0 || v > 1)
                    || step.DistanceRoi[2] <= 0 || step.DistanceRoi[3] <= 0)
                {
                    errors.Add($"{at}.distance_roi 必须是 0~1 的四个值[x,y,w,h]且w/h>0");
                }
                if (step.Readout is null)
                {
                    errors.Add($"{at}.navigate_to 需要 readout 提供距离正则");
                }
                else if (step.Readout.Scale < 0)
                {
                    errors.Add($"{at}.readout.scale 不能为负");
                }
                if (step.FarThresholdM <= 0)
                {
                    errors.Add($"{at}.far_threshold_m 必须大于0");
                }
                if (step.GuideRoi is not { Length: 4 } || step.GuideRoi.Any(v => v < 0))
                {
                    errors.Add($"{at}.guide_roi 必须是四个非负像素值[x0,y0,x1,y1]");
                }
                if (step.GuideBand is null)
                {
                    errors.Add($"{at}.navigate_to 需要 guide_band 提供黄线颜色");
                }
                if (step.WalkHoldMs is < 0 or > 5000)
                {
                    errors.Add($"{at}.walk_hold_ms 必须在 0~5000");
                }
                if (step.SteerDeadzoneDeg is < 0 or > 180)
                {
                    errors.Add($"{at}.steer_deadzone_deg 必须在 0~180");
                }
                if (step.RecognitionTimeoutMs is < 0 or > 10000)
                {
                    errors.Add($"{at}.recognition_timeout_ms 必须在 0~10000");
                }
                if (step.TurnMaxTicks is < 1 or > 3000)
                {
                    errors.Add($"{at}.turn_max_ticks 必须在 1~3000");
                }
            }
            if (step.Action == "mouse_move")
            {
                if (step.Dx == 0 && step.Dy == 0)
                {
                    errors.Add($"{at}.mouse_move 需要非零 dx/dy");
                }
                else if (step.Dx is < -4000 or > 4000 || step.Dy is < -4000 or > 4000)
                {
                    errors.Add($"{at}.dx/dy 必须在 -4000~4000");
                }
            }
            else if (step.Dx != 0 || step.Dy != 0)
            {
                errors.Add($"{at}.dx/dy 仅支持 mouse_move");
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
                && step.Readout is null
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
            if (step.Action == "close" && step.AtPct is { } closeOverride
                && (closeOverride.Length != 2 || closeOverride.Any(v => v is < 0 or > 1)))
            {
                errors.Add($"{at}.at_pct 覆盖坐标必须在 0~1 且长度为2");
            }
            if (step.Action == "drag")
            {
                if (step.FromPct is not { Length: 2 } || step.FromPct.Any(v => v is < 0 or > 1))
                {
                    errors.Add($"{at}.from_pct 必须是 0~1 的两个坐标");
                }
                if (step.ToPct is not { Length: 2 } || step.ToPct.Any(v => v is < 0 or > 1))
                {
                    errors.Add($"{at}.to_pct 必须是 0~1 的两个坐标");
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
            if (step.Action == "click_if")
            {
                if (string.IsNullOrWhiteSpace(step.Anchor)
                    && (step.Anchors.Count == 0 || step.Anchors.Any(string.IsNullOrWhiteSpace)))
                {
                    errors.Add($"{at}.click_if 缺少 anchor 或 anchors");
                }
                if (step.AtPct is not { Length: 2 })
                {
                    errors.Add($"{at}.click_if 缺少 at_pct 或长度不为2");
                }
                else if (step.AtPct.Any(v => v is < 0 or > 1))
                {
                    errors.Add($"{at}.at_pct 坐标必须在 0~1");
                }
            }
            if (step.UntilGone && step.Action != "wait")
            {
                errors.Add($"{at}.until_gone 仅支持 wait");
            }
            if (step.Action == "wait" && step.UntilGone
                && string.IsNullOrWhiteSpace(step.Anchor)
                && (step.Anchors.Count == 0 || step.Anchors.Any(string.IsNullOrWhiteSpace)))
            {
                errors.Add($"{at}.until_gone 需要 anchor 或 anchors");
            }
            if (step.Action is "press" or "next" && string.IsNullOrWhiteSpace(step.Key))
            {
                errors.Add($"{at} 缺少 key");
            }
            if (step.Expect is not null && !pages.ContainsKey(step.Expect))
            {
                errors.Add($"{at}.expect 页面不存在: {step.Expect}");
            }
            foreach (string page in step.ExpectAny)
            {
                if (!pages.ContainsKey(page)) { errors.Add($"{at}.expect_any 页面不存在: {page}"); }
            }
            foreach (string page in step.TimeoutExpectAny)
            {
                if (!pages.ContainsKey(page)) { errors.Add($"{at}.timeout_expect_any 页面不存在: {page}"); }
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
            if (step.DoublePress && step.Action is not ("press" or "next" or "click" or "click_any" or "click_at" or "click_if" or "close" or "click_label"))
            {
                errors.Add($"{at}.double_press 仅支持 press/next/click类");
            }
            if (step.Reason is not null && step.Action != "call_agent")
            {
                errors.Add($"{at}.reason 仅支持 call_agent");
            }
            if (step.IncludeSnapshot && step.Action != "call_agent")
            {
                errors.Add($"{at}.include_snapshot 仅支持 call_agent");
            }
            if (step.Prompt is not null && step.Action != "call_agent")
            {
                errors.Add($"{at}.prompt 仅支持 call_agent");
            }
            if (step.Once && step.Action != "call_agent")
            {
                errors.Add($"{at}.once 仅支持 call_agent");
            }
            if (step.PressGapMs is < 0 or > 10000)
            {
                errors.Add($"{at}.press_gap_ms 必须在 0~10000");
            }
            if (step.HoldMs is < 0 or > 10000)
            {
                errors.Add($"{at}.hold_ms 必须在 0~10000");
            }
            if (step.HoldMs > 0 && step.Action is not ("press" or "next"))
            {
                errors.Add($"{at}.hold_ms 仅支持 press/next");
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
                if (step.Action is not ("press" or "next" or "click_at" or "capture_label" or "click_template" or "turn_until_centered" or "tap_target")) { errors.Add($"{at}.interval_ms 仅支持 press/next/click_at/capture_label/click_template/turn_until_centered/tap_target"); }
                if (step.Action is not ("capture_label" or "click_template" or "turn_until_centered" or "tap_target") && step.Expect is null && step.ExpectAny.Count == 0) { errors.Add($"{at}.interval_ms 需要配合 expect 或 expect_any"); }
            }
        }
    }
}
