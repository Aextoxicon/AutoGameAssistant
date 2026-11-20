using System.Text.Json;
using System.Text.Json.Nodes;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

// 人工提名保留项与新增项，框架负责裁剪与拼接
public sealed record IrSelection(
    IReadOnlyList<string> KeepElements,
    IReadOnlyList<string> KeepSentinels,
    IReadOnlyList<string> KeepRois,
    IReadOnlyList<string> LoopOrder,
    IReadOnlyList<RoiDef>? AddRois = null,
    IReadOnlyList<SentinelDef>? AddSentinels = null,
    IReadOnlyList<SemanticElement>? AddElements = null,
    IReadOnlyList<NamedActionDef>? AddActions = null,
    IReadOnlyList<LoopDef>? AddLoops = null)
{
    public static IrSelection Empty => new([], [], [], []);
}

public sealed record CompileResult(bool Success, string Path, GameConfig? Config, IReadOnlyList<string> Errors)
{
    public static CompileResult Fail(string error) => new(false, "", null, [error]);
}

public static class IrCompiler
{
    private const int MaxAddPerKind = 64;

    public static IrSelection ParsePlan(string json)
    {
        CompilePlan? plan = AgaJson.ParsePlan(json)
            ?? throw new JsonException("编译计划为空");
        return FromPlan(plan);
    }

    // loops为空时按add_loops顺序补齐，否则整份plan编不出流程
    public static IrSelection EnsureLoopOrder(IrSelection selection, out bool derived)
    {
        derived = false;
        if (selection.LoopOrder.Count > 0 || selection.AddLoops is not { Count: > 0 })
        {
            return selection;
        }

        derived = true;
        return selection with { LoopOrder = [.. selection.AddLoops.Select(x => x.Id)] };
    }

    public static IrSelection FromPlan(CompilePlan plan) => new(
        plan.KeepElements, plan.KeepSentinels, plan.KeepRois, plan.Loops,
        plan.AddRois, plan.AddSentinels, plan.AddElements, plan.AddActions, plan.AddLoops);

    public static CompileResult Compile(
        GameConfig candidate, IrSelection plan, string outputPath, bool force)
    {
        if (plan.LoopOrder.Count == 0)
        {
            return CompileResult.Fail("编译计划缺少 loops，无法生成可执行流程");
        }

        if (File.Exists(outputPath) && !force)
        {
            return CompileResult.Fail($"已存在: {outputPath}（如需覆盖加 --force）");
        }

        GameConfig config = Clone(candidate);

        // 新增项进候选池，才能被keep选中或被loop引用
        List<string> addErrors = ApplyAdditions(config, plan);
        if (addErrors.Count > 0) { return new CompileResult(false, "", null, addErrors); }

        HashSet<string> keepLoops = new(plan.LoopOrder, StringComparer.Ordinal);
        List<string> unknown = plan.LoopOrder
            .Where(id => config.Loop.All(x => x.Id != id)).ToList();
        if (unknown.Count > 0)
        {
            return CompileResult.Fail($"编译计划引用了不存在的 loop: {string.Join(",", unknown)}");
        }

        config.Loop.RemoveAll(x => !keepLoops.Contains(x.Id));
        ReorderAndLink(config.Loop, plan.LoopOrder);

        // 新增项即显式保留，不该在随后的减法里被剪掉
        HashSet<string> keepElements = new(plan.KeepElements, StringComparer.Ordinal);
        keepElements.UnionWith((plan.AddElements ?? []).Select(x => x.Id));
        // loop断言引用到的元素即使未提名也保留，否则裁剪后校验必失败
        foreach (string source in ReferencedSignals(config.Loop))
        {
            if (config.SemanticTable.Any(x => x.Id == source)) { keepElements.Add(source); }
        }

        HashSet<string> keepSentinels = new(plan.KeepSentinels, StringComparer.Ordinal);
        keepSentinels.UnionWith((plan.AddSentinels ?? []).Select(x => x.Id));
        HashSet<string> keepRois = new(plan.KeepRois, StringComparer.Ordinal);
        keepRois.UnionWith((plan.AddRois ?? []).Select(x => x.Id));

        // 元素的识别规则也引用哨兵与ROI，漏补会让when指向已删除的定义
        foreach (SemanticElement element in config.SemanticTable)
        {
            if (!keepElements.Contains(element.Id) || element.When is null) { continue; }

            switch (element.When.Op)
            {
                case PredicateOp.Sentinel:
                case PredicateOp.HsvRange:
                    keepSentinels.Add(element.When.Source);
                    break;
                case PredicateOp.OcrContains:
                    // source为空表示全屏找锚点，不指向具体ROI
                    if (!string.IsNullOrWhiteSpace(element.When.Source))
                    {
                        keepRois.Add(element.When.Source);
                    }
                    break;
            }
        }

        config.SemanticTable.RemoveAll(x => !keepElements.Contains(x.Id));
        config.CoordinateTable.Sentinels.RemoveAll(x => !keepSentinels.Contains(x.Id));

        // sentinel引用的ROI同理，漏掉会让哨兵指向不存在的ROI
        foreach (SentinelDef sentinel in config.CoordinateTable.Sentinels)
        {
            keepRois.Add(sentinel.RoiRef);
        }

        config.CoordinateTable.Rois.RemoveAll(x => !keepRois.Contains(x.Id));
        // 裁剪后的IR与旧经验，golden样本，图例已无对应关系，留着会被后续回归误用
        config.Experience.Clear();
        config.Provenance.GoldenRefs.Clear();
        config.Provenance.Fixtures.Clear();

        IReadOnlyList<string> errors = ConfigValidator.Validate(config, requireContent: true);
        if (errors.Count > 0) { return new CompileResult(false, "", null, errors); }

        byte[] bytes = WriteIndented(config);
        try { File.WriteAllBytes(outputPath, bytes); }
        catch (IOException e) { return CompileResult.Fail($"写入失败: {e.Message}"); }

        return new CompileResult(true, outputPath, config, []);
    }

    // 先查重与上限，再塞进候选池，验证态一律归零，不信任plan里写的状态
    private static List<string> ApplyAdditions(GameConfig config, IrSelection plan)
    {
        List<string> errors = [];
        List<RoiDef> rois = [.. (plan.AddRois ?? [])];
        List<SentinelDef> sentinels = [.. (plan.AddSentinels ?? [])];
        List<SemanticElement> elements = [.. (plan.AddElements ?? [])];
        List<NamedActionDef> actions = [.. (plan.AddActions ?? [])];
        List<LoopDef> loops = [.. (plan.AddLoops ?? [])];

        CheckLimit("add_rois", rois.Count, errors);
        CheckLimit("add_sentinels", sentinels.Count, errors);
        CheckLimit("add_elements", elements.Count, errors);
        CheckLimit("add_actions", actions.Count, errors);
        CheckLimit("add_loops", loops.Count, errors);

        HashSet<string> roiIds = new(config.CoordinateTable.Rois.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> sentinelIds = new(config.CoordinateTable.Sentinels.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> elementIds = new(config.SemanticTable.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> actionIds = new(config.Action.Actions.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> verbIds = new(config.Action.Verbs.Select(x => x.Id), StringComparer.Ordinal);
        HashSet<string> loopIds = new(config.Loop.Select(x => x.Id), StringComparer.Ordinal);

        foreach (RoiDef roi in rois)
        {
            CheckId("add_rois", roi.Id, roiIds, errors);
            if (roi.Pct.Length != 4)
            {
                errors.Add($"add_rois/{roi.Id} 的 pct 必须是 [x,y,w,h]");
            }
        }

        foreach (SentinelDef sentinel in sentinels)
        {
            CheckId("add_sentinels", sentinel.Id, sentinelIds, errors);
            if (sentinel.HsvMin.Length != 3 || sentinel.HsvMax.Length != 3)
            {
                errors.Add($"add_sentinels/{sentinel.Id} 的 hsv 必须是三元组");
            }
        }

        var knownRois = new HashSet<string>(roiIds, StringComparer.Ordinal);
        knownRois.UnionWith(rois.Select(x => x.Id));
        foreach (SentinelDef sentinel in sentinels)
        {
            if (!knownRois.Contains(sentinel.RoiRef))
            {
                errors.Add($"add_sentinels/{sentinel.Id} 引用了不存在的 roi: {sentinel.RoiRef}");
            }
        }

        var knownSentinels = new HashSet<string>(sentinelIds, StringComparer.Ordinal);
        knownSentinels.UnionWith(sentinels.Select(x => x.Id));
        foreach (SemanticElement element in elements)
        {
            CheckId("add_elements", element.Id, elementIds, errors);
            ResetVerification(element);
            if (element.When is null)
            {
                errors.Add($"add_elements/{element.Id} 缺少 when，识别不出来");
                continue;
            }

            switch (element.When.Op)
            {
                // source为空表示全屏找锚点，不需要ROI也合法
                case PredicateOp.OcrContains when string.IsNullOrWhiteSpace(element.When.Source):
                case PredicateOp.OcrContains when knownRois.Contains(element.When.Source):
                case PredicateOp.Sentinel when knownSentinels.Contains(element.When.Source):
                case PredicateOp.HsvRange when knownSentinels.Contains(element.When.Source):
                    break;
                default:
                    errors.Add(
                        $"add_elements/{element.Id} 的 when 不可执行: {element.When.Op} -> {element.When.Source}");
                    break;
            }
        }

        var knownElements = new HashSet<string>(elementIds, StringComparer.Ordinal);
        knownElements.UnionWith(elements.Select(x => x.Id));
        foreach (NamedActionDef action in actions)
        {
            CheckId("add_actions", action.Id, actionIds, errors);
            if (!verbIds.Contains(action.Verb))
            {
                errors.Add($"add_actions/{action.Id} 引用了未声明的 verb: {action.Verb}");
            }

            if (!string.IsNullOrWhiteSpace(action.ClickTarget)
                && !knownElements.Contains(action.ClickTarget))
            {
                errors.Add($"add_actions/{action.Id} 引用了不存在的元素: {action.ClickTarget}");
            }
        }

        foreach (LoopDef loop in loops)
        {
            CheckId("add_loops", loop.Id, loopIds, errors);
            ResetVerification(loop);
        }

        var knownLoops = new HashSet<string>(loopIds, StringComparer.Ordinal);
        knownLoops.UnionWith(loops.Select(x => x.Id));
        foreach (LoopDef loop in loops)
        {
            foreach (BranchDef branch in loop.Branches)
            {
                if (!knownLoops.Contains(branch.Next)
                    && !branch.Next.Equals("same_loop", StringComparison.Ordinal)
                    && !branch.Next.Equals("exit", StringComparison.Ordinal)
                    && !branch.Next.Equals("suspend", StringComparison.Ordinal))
                {
                    errors.Add($"add_loops/{loop.Id} 的分支目标不存在: {branch.Next}");
                }
            }
        }

        if (errors.Count > 0) { return errors; }

        config.CoordinateTable.Rois.AddRange(rois);
        config.CoordinateTable.Sentinels.AddRange(sentinels);
        config.SemanticTable.AddRange(elements);
        config.Action.Actions.AddRange(actions);
        config.Loop.AddRange(loops);
        return errors;
    }

    private static void ResetVerification(SemanticElement element)
    {
        element.Origin = ConfigOrigin.Human;
        element.Status = ExperienceStatus.Hypothesis;
        element.PassCount = 0;
        element.FailCount = 0;
    }

    private static void ResetVerification(LoopDef loop)
    {
        loop.Status = ExperienceStatus.Hypothesis;
    }

    private static void CheckLimit(string kind, int count, List<string> errors)
    {
        if (count > MaxAddPerKind)
        {
            errors.Add($"{kind} 一次最多新增 {MaxAddPerKind} 项，实际 {count}");
        }
    }

    private static void CheckId(string kind, string id, HashSet<string> known, List<string> errors)
    {
        if (id.Length == 0 || !char.IsAsciiLetterLower(id[0]) || id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_'))
        {
            errors.Add($"{kind} 的 id 不合规（须 [a-z][a-z0-9_]*）: {id}");
            return;
        }

        if (!known.Add(id))
        {
            errors.Add($"{kind} 的 id 与现有配置冲突或重复: {id}");
        }
    }

    // 按提名顺序重排循环链，除else外的分支一律改写Next指向下一环，末环写exit
    // else是环内兜底，走不走下一环由该loop自己决定，保持原目标不动
    private static void ReorderAndLink(List<LoopDef> graph, IReadOnlyList<string> order)
    {
        Dictionary<string, LoopDef> byId = graph.ToDictionary(x => x.Id, StringComparer.Ordinal);
        graph.Clear();
        for (int i = 0; i < order.Count; i++)
        {
            LoopDef loop = byId[order[i]];
            string next = i + 1 < order.Count ? order[i + 1] : "exit";
            for (int b = 0; b < loop.Branches.Count; b++)
            {
                BranchDef branch = loop.Branches[b];
                // 跳转拍不动作，串了链动作就永远发不出去
                // 只改去向不重建对象，重建会漏掉后加的字段
                if (string.IsNullOrWhiteSpace(branch.Do)
                    && !branch.When.Equals("else", StringComparison.Ordinal))
                {
                    branch.Next = next;
                }
            }

            graph.Add(loop);
        }
    }

    private static IEnumerable<string> ReferencedSignals(List<LoopDef> graph)
    {
        foreach (LoopDef loop in graph)
        {
            if (loop.Until is not null) { yield return loop.Until.Source; }
            foreach (Predicate guard in loop.Guards) { yield return guard.Source; }
            foreach (BranchDef branch in loop.Branches)
            {
                if (branch.Guard is not null) { yield return branch.Guard.Source; }
            }
        }
    }

    // 带缩进落盘，内容哈希仍以AgaJson的归一化字节为准
    internal static byte[] WriteIndented(GameConfig config)
    {
        byte[] compact = AgaJson.SerializeConfig(config);
        if (config.NegativeExpectAcknowledged.Count > 0)
        {
            compact = InjectAcknowledged(compact, config.NegativeExpectAcknowledged);
        }
        using JsonDocument doc = JsonDocument.Parse(compact);
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        using (var writer = new Utf8JsonWriter(stream, options))
        {
            doc.RootElement.WriteTo(writer);
        }

        return stream.ToArray();
    }

    // 已登记的负向expect是元字段，序列化不带，重编译时显式写回，避免每次编译手工补
    private static byte[] InjectAcknowledged(byte[] compact, IReadOnlyList<string> acknowledged)
    {
        JsonNode root = JsonNode.Parse(compact)!;
        JsonObject notes = root["_schema_notes"]?.AsObject() ?? new JsonObject();
        notes["_known_negative_expects"] = new JsonArray(
            acknowledged.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        root["_schema_notes"] = notes;
        return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    internal static GameConfig Clone(GameConfig source)
    {
        GameConfig? copy = AgaJson.ParseConfig(
            System.Text.Encoding.UTF8.GetString(AgaJson.SerializeConfig(source)));
        if (copy is null) { throw new InvalidOperationException("配置深拷贝失败"); }
        copy.NegativeExpectAcknowledged = [.. source.NegativeExpectAcknowledged];
        return copy;
    }

}
