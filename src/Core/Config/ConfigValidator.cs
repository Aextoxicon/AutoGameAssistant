using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public static class ConfigValidator
{
    // 引擎内置信号白名单代表无需在配置声明即可被断言引用
    private static readonly HashSet<string> BuiltinSignals = new(StringComparer.Ordinal)
    {
        "distance", "cursor_offset", "enemy_hp_delta", "modal_text",
        "scene_fingerprint", "progress_stall", "focus", "capture_ok", "input_ack"
    };

    internal static bool IsBuiltinSignal(string id) => BuiltinSignals.Contains(id);

    // same_loop留在本环，exit退出，suspend挂起
    private static readonly HashSet<string> BuiltinTargets = new(StringComparer.Ordinal)
    {
        "same_loop", "exit", "suspend"
    };

    public const int CurrentSchemaVersion = 1;
    // hypothesis→verified需连续通过5次assert_after
    public const int PromotionPassCount = 5;

    // Signals会随语义表遍历增长，故持有引用而非快照
    private sealed record ValidationScope(
        HashSet<string> Signals, HashSet<string> Rois, HashSet<string> Sentinels, HashSet<string> Elements);

    // 负向证据在断言语境判Success不可信，列出需改正向证据的位置供--check提示
    public static IReadOnlyList<string> NegativeExpectations(GameConfig config)
    {
        HashSet<string> acknowledged = new(config.NegativeExpectAcknowledged, StringComparer.Ordinal);
        List<string> found = [];
        for (int i = 0; i < config.Loop.Count; i++)
        {
            LoopDef loop = config.Loop[i];
            for (int j = 0; j < loop.Branches.Count; j++)
            {
                BranchDef branch = loop.Branches[j];
                for (int k = 0; k < branch.Expect.Count; k++)
                {
                    if (IsNegative(branch.Expect[k])
                        && !acknowledged.Contains($"{loop.Id}|{branch.When}|{k}"))
                    {
                        found.Add($"loop[{i}]({loop.Id}).branches[{j}]({branch.When}).expect[{k}]");
                    }
                }
            }
        }

        List<Predicate> after = config.Action.Atomic.AssertAfter;
        for (int k = 0; k < after.Count; k++)
        {
            if (IsNegative(after[k]) && !acknowledged.Contains($"assert_after|{k}"))
            {
                found.Add($"action.atomic.assert_after[{k}]");
            }
        }

        return found;
    }

    private static bool IsNegative(Predicate p) =>
        p.Negate ^ (p.Op == PredicateOp.SignalAbsent);

    // 自救目标解析不到只是安全挂起不是配错，故只做提示不硬拒
    public static string? UnresolvedFallback(GameConfig config)
    {
        if (!config.Action.OnAssertFail.Immediate.Equals(
            FailActionDef.FallbackDefensive, StringComparison.Ordinal))
        {
            return null;
        }

        string target = config.FailurePolicy.FallbackDefensive;
        return config.Loop.Any(x => x.Id.Equals(target, StringComparison.Ordinal)) ? null : target;
    }

    // 模板级放行空池，IR级要求三表非空，避免空配置过检后到运行期才暴露
    public static IReadOnlyList<string> Validate(GameConfig config, bool requireContent = false)
    {
        List<string> errors = [];
        ValidationScope scope = new(
            new HashSet<string>(BuiltinSignals, StringComparer.Ordinal),
            new HashSet<string>(config.CoordinateTable.Rois.Select(x => x.Id), StringComparer.Ordinal),
            new HashSet<string>(config.CoordinateTable.Sentinels.Select(x => x.Id), StringComparer.Ordinal),
            new HashSet<string>(config.SemanticTable.Select(x => x.Id), StringComparer.Ordinal));

        if (requireContent)
        {
            if (config.SemanticTable.Count == 0)
            {
                errors.Add("semantic_table 不能为空（IR级校验）");
            }

            if (config.CoordinateTable.Rois.Count == 0)
            {
                errors.Add("coordinate_table.rois 不能为空（IR级校验）");
            }

            if (config.Loop.Count == 0)
            {
                errors.Add("loop 不能为空（IR级校验）");
            }
        }

        ValidateMeta(config.Meta, errors);
        ValidateCoordinateTable(config.CoordinateTable, config.Action, errors);
        ValidateSemanticTable(config.SemanticTable, scope, errors);
        ValidatePages(config.Pages, scope, errors);
        ValidateAction(config.Action, scope, errors);
        ValidateLoop(config.Loop, config.Action, scope, errors);
        ValidateFailurePolicy(config.FailurePolicy, errors);
        ValidateExperience(config.Experience, errors);

        return errors;
    }

    private static void ValidateMeta(ConfigMeta meta, List<string> errors)
    {
        if (meta.SchemaVersion != CurrentSchemaVersion)
        {
            errors.Add($"meta.schema_version 应为 {CurrentSchemaVersion}，实际 {meta.SchemaVersion}");
        }

        if (!meta.GameId.StartsWith("urn:autogame:game:", StringComparison.Ordinal))
        {
            errors.Add("meta.game_id 必须是 urn:autogame:game:<id> 形式");
        }

        if (string.IsNullOrWhiteSpace(meta.GameName))
        {
            errors.Add("meta.game_name 不能为空");
        }

        if (!meta.Namespace.Contains("urn:autogame:generic", StringComparer.Ordinal))
        {
            errors.Add("meta.namespace 缺少 urn:autogame:generic");
        }

        if (!meta.Namespace.Contains(meta.GameId, StringComparer.Ordinal) && meta.GameId.Length > 0)
        {
            errors.Add("meta.namespace 缺少与 game_id 一致的游戏命名空间");
        }
    }

    private static void ValidateSemanticTable(
        List<SemanticElement> table, ValidationScope scope, List<string> errors)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (SemanticElement element in table)
        {
            if (string.IsNullOrWhiteSpace(element.Id))
            {
                errors.Add("semantic_table 存在空 id");
                continue;
            }

            if (!ids.Add(element.Id))
            {
                errors.Add($"semantic_table id 重复: {element.Id}");
            }

            if (element.When is not null)
            {
                ValidateElementWhen($"semantic_table/{element.Id}.when", element, scope, errors);

                // 读数只对ROI内的OCR行有意义，全屏锚点的行不属于这块ROI
                if (element.Readout is not null
                    && (element.When.Op != PredicateOp.OcrContains
                        || string.IsNullOrWhiteSpace(element.When.Source)))
                {
                    errors.Add($"semantic_table/{element.Id} 的 readout 需要 OcrContains 且指定 source ROI");
                }
            }
            else if (element.Readout is not null)
            {
                errors.Add($"semantic_table/{element.Id} 有 readout 但缺少 when");
            }

            scope.Signals.Add(element.Id);

            if (element.Status == ExperienceStatus.Verified && element.PassCount < PromotionPassCount)
            {
                errors.Add($"semantic_table/{element.Id} 已 verified 但 pass_count < {PromotionPassCount}");
            }
        }
    }

    private static void ValidatePages(List<PageDef> pages, ValidationScope scope, List<string> errors)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (PageDef page in pages)
        {
            if (string.IsNullOrWhiteSpace(page.Id))
            {
                errors.Add("pages 存在空 id");
                continue;
            }

            if (!ids.Add(page.Id))
            {
                errors.Add($"pages id 重复: {page.Id}");
            }

            if (page.Anchors.Count == 0)
            {
                errors.Add($"pages/{page.Id} 至少需要一个锚点");
                continue;
            }

            if (!page.Anchors.Any(x => x.Required))
            {
                errors.Add($"pages/{page.Id} 至少需要一个 required 锚点");
            }

            foreach (PageAnchor anchor in page.Anchors)
            {
                if (string.IsNullOrWhiteSpace(anchor.Text))
                {
                    errors.Add($"pages/{page.Id} 存在空锚点文本");
                }

                if (!string.IsNullOrWhiteSpace(anchor.Source) && !scope.Rois.Contains(anchor.Source))
                {
                    errors.Add($"pages/{page.Id} 引用了不存在的 roi: {anchor.Source}");
                }
            }
        }
    }

    // 元素把自身id当观测源是空壳，没有任何屏幕证据能支撑它
    private static void ValidateElementWhen(
        string path, SemanticElement element, ValidationScope scope, List<string> errors)
    {
        Predicate when = element.When!;
        if (when.Op == PredicateOp.SignalPresent && when.Source.Equals(element.Id, StringComparison.Ordinal))
        {
            errors.Add($"{path} 把自身当观测源，等于声明了一个识别不出来的元素");
            return;
        }

        ValidatePredicate(path, when, scope, errors);
    }

    private static void ValidateCoordinateTable(
        CoordinateTable table, ActionIr actionIr, List<string> errors)
    {
        HashSet<string> roiIds = new(StringComparer.Ordinal);
        foreach (RoiDef roi in table.Rois)
        {
            if (string.IsNullOrWhiteSpace(roi.Id))
            {
                errors.Add("coordinate_table.rois 存在空 id");
                continue;
            }

            if (!roiIds.Add(roi.Id))
            {
                errors.Add($"coordinate_table.rois id 重复: {roi.Id}");
            }

            if (roi.Pct.Length != 4)
            {
                errors.Add($"coordinate_table.rois/{roi.Id} 的 pct 必须是 [x,y,w,h]");
                continue;
            }

            for (int i = 0; i < 4; i++)
            {
                if (roi.Pct[i] < 0 || roi.Pct[i] > 1)
                {
                    errors.Add($"coordinate_table.rois/{roi.Id} 的 pct[{i}] 超出 [0,1]");
                }
            }

            if (roi.Pct[2] <= 0 || roi.Pct[3] <= 0)
            {
                errors.Add($"coordinate_table.rois/{roi.Id} 的宽高必须为正");
            }

            if (roi.Pct[0] + roi.Pct[2] > 1.000001 || roi.Pct[1] + roi.Pct[3] > 1.000001)
            {
                errors.Add($"coordinate_table.rois/{roi.Id} 越出客户区");
            }
        }

        if (table.Ocr.Engine is not ("winocr" or "simd"))
        {
            errors.Add($"coordinate_table.ocr.engine 不支持: {table.Ocr.Engine}");
        }

        foreach (SentinelDef sentinel in table.Sentinels)
        {
            if (!roiIds.Contains(sentinel.RoiRef))
            {
                errors.Add($"coordinate_table.sentinels/{sentinel.Id} 引用了不存在的 roi: {sentinel.RoiRef}");
            }

            if (sentinel.HsvMin.Length != 3 || sentinel.HsvMax.Length != 3)
            {
                errors.Add($"coordinate_table.sentinels/{sentinel.Id} 的 hsv 必须是三元组");
            }

            foreach (double value in sentinel.HsvMin.Concat(sentinel.HsvMax))
            {
                if (value < 0 || value > 1)
                {
                    errors.Add($"coordinate_table.sentinels/{sentinel.Id} 的 hsv 分量超出 [0,1]");
                    break;
                }
            }

            if (sentinel.MinRatio is < 0 or > 1)
            {
                errors.Add($"coordinate_table.sentinels/{sentinel.Id} 的 min_ratio 超出 [0,1]");
            }
        }

        HashSet<string> verbs = new(actionIr.Verbs.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach ((string verb, string key) in table.KeyMap)
        {
            if (!verbs.Contains(verb))
            {
                errors.Add($"coordinate_table.key_map 的 verb 未声明: {verb}");
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                errors.Add($"coordinate_table.key_map/{verb} 的键位为空");
                continue;
            }

            if (!keys.Add(key))
            {
                errors.Add($"coordinate_table.key_map 键位冲突: {key}");
            }
        }

        if (table.MoveVec.PwmMs < 1 || table.MoveVec.PwmMs > 100)
        {
            errors.Add("coordinate_table.move_vec.pwm_ms 超出 [1,100]");
        }
    }

    private static void ValidateAction(ActionIr ir, ValidationScope scope, List<string> errors)
    {
        if (ir.Verbs.Count == 0)
        {
            errors.Add("action.verbs 不能为空");
        }

        if (ir.Verbs.Any(x => string.IsNullOrWhiteSpace(x.Id)))
        {
            errors.Add("action.verbs 存在空id");
        }

        if (ir.Verbs.Count != ir.Verbs.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count())
        {
            errors.Add("action.verbs 存在重复项");
        }

        foreach (VerbDef verb in ir.Verbs)
        {
            if (verb.Burst is < 1 or > 5)
            {
                errors.Add($"action.verbs/{verb.Id} 的 burst 超出 [1,5]");
            }

            if (verb.KeyIntervalMs is < 0 or > 2000)
            {
                errors.Add($"action.verbs/{verb.Id} 的 key_interval_ms 超出 [0,2000]");
            }

            if (verb.CooldownMs is < 0 or > 10000)
            {
                errors.Add($"action.verbs/{verb.Id} 的 cooldown_ms 超出 [0,10000]");
            }

            if (verb.CooldownJitterMs is < 0 or > 10000)
            {
                errors.Add($"action.verbs/{verb.Id} 的 cooldown_jitter_ms 超出 [0,10000]");
            }

            // 局部独立时未写的字段按0算，因此这里按补齐后的值判上界
            if ((verb.CooldownMs ?? 0) + (verb.CooldownJitterMs ?? 0) > 10000)
            {
                errors.Add($"action.verbs/{verb.Id} 的 cooldown_ms + cooldown_jitter_ms 超出 10000");
            }
        }

        if (ir.Atomic.MaxMs < 1 || ir.Atomic.MaxMs > 500)
        {
            errors.Add("action.atomic.max_ms 超出 [1,500]");
        }

        if (ir.KeyIntervalMs is < 0 or > 2000)
        {
            errors.Add("action.key_interval_ms 超出 [0,2000]");
        }

        if (ir.CooldownMs is < 0 or > 10000)
        {
            errors.Add("action.cooldown_ms 超出 [0,10000]");
        }

        if (ir.CooldownJitterMs is < 0 or > 10000)
        {
            errors.Add("action.cooldown_jitter_ms 超出 [0,10000]");
        }

        if (ir.CooldownMs + ir.CooldownJitterMs > 10000)
        {
            errors.Add("action.cooldown_ms + action.cooldown_jitter_ms 超出 10000");
        }

        if (ir.Atomic.AssertAfter.Count == 0)
        {
            errors.Add("action.atomic.assert_after 不能为空");
        }

        // 去路只有两种，写错会让失败处置静默落回挂起
        if (!ir.OnAssertFail.Immediate.Equals(FailActionDef.FallbackDefensive, StringComparison.Ordinal)
            && !ir.OnAssertFail.Immediate.Equals(FailActionDef.SuspendNow, StringComparison.Ordinal))
        {
            errors.Add($"action.on_assert_fail.immediate 只能是 suspend 或 fallback_defensive: {ir.OnAssertFail.Immediate}");
        }

        foreach (Predicate predicate in ir.Atomic.AssertBefore.Concat(ir.Atomic.AssertAfter))
        {
            ValidatePredicate("action.atomic", predicate, scope, errors);
        }

        if (ir.OnWarn != "suspend")
        {
            errors.Add("action.on_warn 只允许 suspend");
        }

        ValidateNamedActions(ir, scope, errors);
    }

    // 具名动作打包的verb与点击目标必须已声明，否则运行期展开时必挂
    private static void ValidateNamedActions(
        ActionIr ir, ValidationScope scope, List<string> errors)
    {
        HashSet<string> verbs = new(ir.Verbs.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (NamedActionDef action in ir.Actions)
        {
            if (string.IsNullOrWhiteSpace(action.Id))
            {
                errors.Add("action.actions 存在空 id");
                continue;
            }

            if (!ids.Add(action.Id))
            {
                errors.Add($"action.actions id 重复: {action.Id}");
            }

            if (!verbs.Contains(action.Verb))
            {
                errors.Add($"action.actions/{action.Id} 的 verb 未声明: {action.Verb}");
            }

            if (!string.IsNullOrWhiteSpace(action.ClickTarget)
                && !scope.Elements.Contains(action.ClickTarget))
            {
                errors.Add($"action.actions/{action.Id} 的点击目标未声明: {action.ClickTarget}");
            }
        }
    }

    private static void ValidateLoop(
        List<LoopDef> loops, ActionIr action, ValidationScope scope, List<string> errors)
    {
        HashSet<string> loopIds = new(loops.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> verbs = new(action.Verbs.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> named = new(action.Actions.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> elementIds = new(scope.Elements, StringComparer.Ordinal);
        if (loopIds.Count != loops.Count)
        {
            errors.Add("loop 存在重复 id");
        }

        foreach (LoopDef loop in loops)
        {
            string prefix = $"loop/{loop.Id}";
            if (string.IsNullOrWhiteSpace(loop.Id))
            {
                errors.Add("loop 存在空 id");
            }

            if (loop.MaxTicks < 1)
            {
                errors.Add($"{prefix} 的 max_ticks 必须为正");
            }

            if (loop.Until is not null)
            {
                ValidatePredicate($"{prefix}.until", loop.Until, scope, errors);
            }
            foreach (Predicate guard in loop.Guards)
            {
                ValidatePredicate($"{prefix}.guards", guard, scope, errors);
            }

            bool hasElse = false;
            foreach (BranchDef branch in loop.Branches)
            {
                if (branch.When.Equals("else", StringComparison.Ordinal))
                {
                    hasElse = true;
                }

                if (!loopIds.Contains(branch.Next) && !BuiltinTargets.Contains(branch.Next))
                {
                    errors.Add($"{prefix} 的分支目标不存在: {branch.Next}");
                }

                if (branch.Guard is not null)
                {
                    ValidatePredicate($"{prefix}.branches", branch.Guard, scope, errors);
                }

                if (!branch.When.Equals("else", StringComparison.Ordinal) && branch.Guard is null)
                {
                    errors.Add($"{prefix} 的分支 {branch.When} 缺少 guard，条件分支不可判");
                }

                if (!string.IsNullOrWhiteSpace(branch.Do)
                    && !verbs.Contains(branch.Do)
                    && !named.Contains(branch.Do))
                {
                    errors.Add($"{prefix} 的分支动作未声明: {branch.Do}");
                }

                // 点击目标必须是已声明的语义元素，否则运行期永远找不到框
                if (!string.IsNullOrWhiteSpace(branch.ClickTarget)
                    && !elementIds.Contains(branch.ClickTarget))
                {
                    errors.Add($"{prefix} 的分支点击目标未声明: {branch.ClickTarget}");
                }

                if (!string.IsNullOrWhiteSpace(branch.ServoSignal)
                    && !elementIds.Contains(branch.ServoSignal))
                {
                    errors.Add($"{prefix} 的分支伺服信号未声明: {branch.ServoSignal}");
                }

                foreach (Predicate expect in branch.Expect)
                {
                    ValidatePredicate(
                        $"{prefix}.branches/{branch.When}.expect", expect, scope, errors);
                }
            }

            if (loop.EnterSettleTicks < 0)
            {
                errors.Add($"{prefix} 的 enter_settle_ticks 不能为负");
            }

            if (loop.Branches.Count == 0)
            {
                errors.Add($"{prefix} 缺少分支表");
            }

            if (!hasElse)
            {
                errors.Add($"{prefix} 的分支表缺少 else");
            }
        }
    }

    private static void ValidatePredicate(
        string path, Predicate predicate, ValidationScope scope, List<string> errors)
    {
        // 全屏锚点的source为空，表示不限定区域，其余op仍必须有观测源
        bool wholeScreen = predicate.Op == PredicateOp.OcrContains
            && string.IsNullOrWhiteSpace(predicate.Source);

        if (!wholeScreen && string.IsNullOrWhiteSpace(predicate.Source))
        {
            errors.Add($"{path} 的断言缺少观测源");
            return;
        }

        switch (predicate.Op)
        {
            case PredicateOp.OcrContains:
                if (!string.IsNullOrWhiteSpace(predicate.Source) && !scope.Rois.Contains(predicate.Source))
                {
                    errors.Add($"{path} 的 OcrContains 引用了未声明的 ROI: {predicate.Source}");
                }

                if (string.IsNullOrWhiteSpace(predicate.Text))
                {
                    errors.Add($"{path} 的 OcrContains 缺少 text");
                }

                break;

            // 颜色范围只存在于哨兵定义里，两者来源相同
            case PredicateOp.HsvRange:
            case PredicateOp.Sentinel:
                if (!scope.Sentinels.Contains(predicate.Source))
                {
                    errors.Add($"{path} 的 {predicate.Op} 引用了未声明的哨兵: {predicate.Source}");
                }

                break;

            default:
                if (!scope.Signals.Contains(predicate.Source))
                {
                    errors.Add($"{path} 引用了未定义观测源: {predicate.Source}");
                }

                break;
        }
    }

    private static void ValidateFailurePolicy(FailurePolicy policy, List<string> errors)
    {
        if (policy.ErrorCodes.Count == 0)
        {
            errors.Add("failure_policy.error_codes 不能为空");
        }

        foreach (string code in policy.ErrorCodes)
        {
            if (!FailureCodes.Produced.Contains(code))
            {
                errors.Add($"failure_policy.error_codes 含未知错误码: {code}");
            }
        }

        var seenClasses = new HashSet<TriageClass>();
        foreach (TriageRule rule in policy.TriageRules)
        {
            if (!seenClasses.Add(rule.Class))
            {
                errors.Add($"failure_policy.triage_rules 重复分诊类别: {rule.Class}");
            }
            if (!TriageCatalog.Actions.Contains(rule.Action, StringComparer.Ordinal))
            {
                errors.Add($"failure_policy.triage_rules/{rule.Class} 未知处置动作: {rule.Action}");
            }
            if (!TriageCatalog.Signals.Contains(rule.Signal, StringComparer.Ordinal))
            {
                errors.Add($"failure_policy.triage_rules/{rule.Class} 未知分诊判据: {rule.Signal}");
            }
        }

        if (policy.Escalation.MaxPerEpisode < 1)
        {
            errors.Add("failure_policy.escalation.max_per_episode 必须为正");
        }

        if (policy.Escalation.CircuitBreakFailRate is < 0 or > 1)
        {
            errors.Add("failure_policy.escalation.circuit_break_fail_rate 超出 [0,1]");
        }
    }

    private static void ValidateExperience(List<ExperienceItem> items, List<string> errors)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (ExperienceItem item in items)
        {
            if (!ids.Add(item.Id))
            {
                errors.Add($"experience id 重复: {item.Id}");
            }

            if (item.Status == ExperienceStatus.Verified)
            {
                if (item.PassCount < PromotionPassCount)
                {
                    errors.Add($"experience/{item.Id} 已 verified 但 pass_count < {PromotionPassCount}");
                }

                if (string.IsNullOrWhiteSpace(item.ContentHash))
                {
                    errors.Add($"experience/{item.Id} 已 verified 但缺少 content_hash");
                }
            }
        }
    }
}
