using System.Text.Json;
using System.Text.Json.Nodes;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public sealed record RecoveryResult(
    bool Success,
    string Path,
    GameConfig? Config,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Errors)
{
    public static RecoveryResult Fail(IReadOnlyList<string> errors) => new(false, "", null, [], errors);
}

// 反哺只保留可脱离坐标的文字锚点与流程
public static class TemplateRecovery
{
    public const string DefaultPath = "build/template.generated.json";

    public static RecoveryResult Recover(
        GameConfig ir,
        GameConfig template,
        string? templateNotesJson,
        string outputPath,
        bool force)
    {
        if (File.Exists(outputPath) && !force)
        {
            return RecoveryResult.Fail([$"已存在: {outputPath}（如需覆盖加 --force）"]);
        }

        List<string> notes = [];
        (List<SemanticElement> elements, HashSet<string> keptElements) = RecoverElements(ir, notes);

        List<VerbDef> verbs = [.. template.Action.Verbs];
        foreach (VerbDef verb in ir.Action.Verbs)
        {
            if (verbs.Any(x => x.Id == verb.Id)) { continue; }
            verbs.Add(CopyVerb(verb));
        }

        HashSet<string> actions = new(verbs.Select(x => x.Id), StringComparer.Ordinal);
        foreach (NamedActionDef action in template.Action.Actions) { actions.Add(action.Id); }
        Dictionary<string, NamedActionDef> named = ir.Action.Actions.ToDictionary(
            x => x.Id, StringComparer.Ordinal);

        List<LoopDef> loops = RecoverLoops(ir, keptElements, actions, named, notes);
        HashSet<string> loopIds = new(loops.Select(x => x.Id), StringComparer.Ordinal);
        RepairLinks(loops, loopIds, notes);

        GameConfig result = IrCompiler.Clone(template);
        result.SemanticTable = elements;
        result.Action.Verbs = verbs;
        result.Loop = loops;
        result.CoordinateTable.Rois = [];
        result.CoordinateTable.Sentinels = [];
        result.CoordinateTable.EmbeddingRefs = [];
        result.Experience = [];
        result.Provenance.GuideSnapshots = [];
        result.Provenance.Fixtures = [];
        result.Provenance.GapReportRefs = [];
        result.Provenance.GoldenRefs = [];
        result.Provenance.ReviewGate = "pending";
        result.Extra = BuildNotes(templateNotesJson, ir.Meta.GameId);

        IReadOnlyList<string> errors = ConfigValidator.Validate(result);
        if (errors.Count > 0) { return RecoveryResult.Fail(errors); }

        byte[] bytes = IrCompiler.WriteIndented(result);
        try
        {
            string full = Path.GetFullPath(outputPath);
            string? dir = Path.GetDirectoryName(full);
            if (dir is not null) { Directory.CreateDirectory(dir); }
            File.WriteAllBytes(full, bytes);
        }
        catch (IOException e)
        {
            return RecoveryResult.Fail([$"写入失败: {e.Message}"]);
        }

        return new RecoveryResult(true, outputPath, result, notes, []);
    }

    // 颜色与哨兵阈值无法脱离坐标
    private static (List<SemanticElement> Elements, HashSet<string> Kept) RecoverElements(
        GameConfig ir, List<string> notes)
    {
        List<SemanticElement> elements = [];
        HashSet<string> kept = new(StringComparer.Ordinal);
        foreach (SemanticElement element in ir.SemanticTable)
        {
            if (element.When is null)
            {
                notes.Add($"丢弃元素 {element.Id}：缺少识别规则");
                continue;
            }

            if (element.When.Op != PredicateOp.OcrContains || string.IsNullOrWhiteSpace(element.When.Text))
            {
                notes.Add(
                    $"丢弃元素 {element.Id}：识别规则 {element.When.Op} 依赖像素坐标或颜色，不属于半通用档");
                continue;
            }

            elements.Add(new SemanticElement
            {
                Id = element.Id,
                Label = element.Label,
                Kind = element.Kind,
                When = new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Source = "",
                    Text = element.When.Text,
                    Negate = element.When.Negate
                },
                State = State.Warn,
                Status = ExperienceStatus.Hypothesis,
                Origin = ConfigOrigin.ModelGenerated
            });
            kept.Add(element.Id);
        }

        return (elements, kept);
    }

    private static List<LoopDef> RecoverLoops(
        GameConfig ir,
        HashSet<string> keptElements,
        HashSet<string> actions,
        Dictionary<string, NamedActionDef> named,
        List<string> notes)
    {
        List<LoopDef> loops = [];
        foreach (LoopDef loop in ir.Loop)
        {
            List<BranchDef> branches = [];
            foreach (BranchDef branch in loop.Branches)
            {
                BranchDef? recovered = RecoverBranch(
                    loop.Id, branch, keptElements, actions, named, notes);
                if (recovered is not null) { branches.Add(recovered); }
            }

            int conditional = branches.Count(x => !x.When.Equals("else", StringComparison.Ordinal));
            if (conditional == 0)
            {
                notes.Add($"丢弃 loop {loop.Id}：分支全部依赖像素坐标，清坐标后没有可判条件");
                continue;
            }

            if (!branches.Any(x => x.When.Equals("else", StringComparison.Ordinal)))
            {
                branches.Add(new BranchDef { When = "else", Next = "same_loop" });
            }

            Predicate? until = null;
            if (loop.Until is not null)
            {
                until = RecoverPredicate(loop.Until, keptElements);
                if (until is null) { notes.Add($"清空 loop {loop.Id} 的 until：条件依赖像素坐标"); }
            }

            List<Predicate> guards = [];
            foreach (Predicate guard in loop.Guards)
            {
                Predicate? recovered = RecoverPredicate(guard, keptElements);
                if (recovered is null) { notes.Add($"清空 loop {loop.Id} 的 guard：条件依赖像素坐标"); }
                else { guards.Add(recovered); }
            }

            loops.Add(new LoopDef
            {
                Id = loop.Id,
                Until = until,
                Guards = guards,
                Progress = loop.Progress,
                Branches = branches,
                OnTableMiss = loop.OnTableMiss,
                MaxTicks = loop.MaxTicks,
                EnterSettleTicks = loop.EnterSettleTicks,
                Status = ExperienceStatus.Hypothesis
            });
        }

        return loops;
    }

    private static BranchDef? RecoverBranch(
        string loopId,
        BranchDef branch,
        HashSet<string> keptElements,
        HashSet<string> actions,
        Dictionary<string, NamedActionDef> named,
        List<string> notes)
    {
        bool isElse = branch.When.Equals("else", StringComparison.Ordinal);
        Predicate? guard = null;
        if (!isElse)
        {
            if (branch.Guard is null)
            {
                notes.Add($"丢弃 loop {loopId} 的分支 {branch.When}：没有 guard，条件不可判");
                return null;
            }

            guard = RecoverPredicate(branch.Guard, keptElements);
            if (guard is null)
            {
                notes.Add($"丢弃 loop {loopId} 的分支 {branch.When}：条件依赖像素坐标");
                return null;
            }
        }

        string doId = branch.Do;
        string click = branch.ClickTarget;
        if (doId.Length > 0 && !actions.Contains(doId))
        {
            // 清坐标后需把具名动作拆回verb与点击目标
            if (named.TryGetValue(doId, out NamedActionDef? action))
            {
                doId = action.Verb;
                if (click.Length == 0) { click = action.ClickTarget; }
            }
            else
            {
                notes.Add($"loop {loopId} 的分支 {branch.When} 引用了未声明的动作 {doId}，改为沿用缺省动作");
                doId = "";
            }
        }

        if (click.Length > 0 && !keptElements.Contains(click))
        {
            notes.Add($"loop {loopId} 的分支 {branch.When} 点击目标 {click} 已丢弃，改为不点击");
            click = "";
        }

        List<Predicate> expect = [];
        foreach (Predicate predicate in branch.Expect)
        {
            Predicate? recovered = RecoverPredicate(predicate, keptElements);
            if (recovered is null) { notes.Add($"清空 loop {loopId} 的分支 {branch.When} 的一条 expect：依赖像素坐标"); }
            else { expect.Add(recovered); }
        }

        return new BranchDef
        {
            When = branch.When,
            Guard = guard,
            Do = doId,
            ClickTarget = click,
            Expect = expect,
            Next = branch.Next
        };
    }

    // OcrContains转全屏锚点，其余op仅保留存活元素或内置信号
    private static Predicate? RecoverPredicate(Predicate predicate, HashSet<string> keptElements)
    {
        switch (predicate.Op)
        {
            case PredicateOp.OcrContains:
                if (string.IsNullOrWhiteSpace(predicate.Text)) { return null; }
                return new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Source = "",
                    Text = predicate.Text,
                    Negate = predicate.Negate
                };
            case PredicateOp.Sentinel:
            case PredicateOp.HsvRange:
                return null;
            default:
                if (predicate.Source.Length == 0) { return null; }

                bool alive = keptElements.Contains(predicate.Source)
                    || ConfigValidator.IsBuiltinSignal(predicate.Source);
                if (!alive) { return null; }
                return new Predicate
                {
                    Op = predicate.Op,
                    Source = predicate.Source,
                    Text = predicate.Text,
                    Value = predicate.Value,
                    WindowTicks = predicate.WindowTicks,
                    Tol = predicate.Tol,
                    Negate = predicate.Negate
                };
        }
    }

    // 环被丢弃后，指向它的分支改走exit，避免指向不存在的目标
    private static void RepairLinks(List<LoopDef> loops, HashSet<string> loopIds, List<string> notes)
    {
        foreach (LoopDef loop in loops)
        {
            foreach (BranchDef branch in loop.Branches)
            {
                if (branch.Next is "same_loop" or "exit" or "suspend") { continue; }
                if (loopIds.Contains(branch.Next)) { continue; }

                notes.Add($"loop {loop.Id} 的分支 {branch.When} 原指向已丢弃的 {branch.Next}，改走 exit");
                branch.Next = "exit";
            }
        }
    }

    private static VerbDef CopyVerb(VerbDef verb) => new()
    {
        Id = verb.Id,
        Burst = verb.Burst,
        KeyIntervalMs = verb.KeyIntervalMs,
        CooldownMs = verb.CooldownMs,
        CooldownJitterMs = verb.CooldownJitterMs
    };

    // 沿用golden说明并记录来源，产物必须经人审才能合并
    private static Dictionary<string, JsonElement> BuildNotes(string? templateNotesJson, string gameId)
    {
        JsonObject notes = string.IsNullOrWhiteSpace(templateNotesJson)
            ? new JsonObject()
            : (JsonObject)JsonNode.Parse(templateNotesJson)!;
        notes["_recovered_from"] = gameId;
        notes["_recovered_at"] = DateTime.UtcNow.ToString("O");
        notes["_recovery"] = "半通用档：保留文字锚点与流程，清空ROI/哨兵/颜色坐标";

        using JsonDocument document = JsonDocument.Parse(notes.ToJsonString());
        return new Dictionary<string, JsonElement> { ["_schema_notes"] = document.RootElement.Clone() };
    }
}
