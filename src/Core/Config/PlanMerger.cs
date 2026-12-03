using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Core.Config;

// 已有内容全保留，新项避让重名id，锚点文字相同的复用已有元素
public static class PlanMerger
{
    // 同名loop视为上次提名产物，替换而不是追加，避免nomination_2/3越堆越多
    public static void DropReplacedLoops(GameConfig baseConfig, CompilePlan plan)
    {
        foreach (LoopDef loop in plan.AddLoops ?? [])
        {
            baseConfig.Loop.RemoveAll(x => x.Id == loop.Id);
        }
    }

    public static CompilePlan Merge(CompilePlan plan, GameConfig baseConfig)
    {
        HashSet<string> roiIds = [.. baseConfig.CoordinateTable.Rois.Select(x => x.Id)];
        HashSet<string> sentinelIds = [.. baseConfig.CoordinateTable.Sentinels.Select(x => x.Id)];
        HashSet<string> elementIds = [.. baseConfig.SemanticTable.Select(x => x.Id)];
        HashSet<string> loopIds = [.. baseConfig.Loop.Select(x => x.Id)];

        // 已有元素按OCR锚点文字建索引，重提名时不重复添加
        Dictionary<string, string> byAnchor = new(StringComparer.Ordinal);
        foreach (SemanticElement element in baseConfig.SemanticTable)
        {
            if (element.When is { Op: PredicateOp.OcrContains } when && when.Text.Trim().Length > 0)
            {
                byAnchor[TextNormalizer.Fold(when.Text)] = element.Id;
            }
        }

        // 先决定元素是复用还是新增，新增的才需要配套ROI
        Dictionary<string, string> elementMap = new(StringComparer.Ordinal);
        Dictionary<string, SemanticElement> pending = new(StringComparer.Ordinal);
        HashSet<string> reusedRois = new(StringComparer.Ordinal);
        List<string> keepElements = [.. baseConfig.SemanticTable.Select(x => x.Id)];
        foreach (SemanticElement element in plan.AddElements ?? [])
        {
            string anchor = element.When?.Text is { } text ? TextNormalizer.Fold(text) : "";
            if (anchor.Length > 0 && byAnchor.TryGetValue(anchor, out string? existing))
            {
                elementMap[element.Id] = existing;
                if (element.When is { Op: PredicateOp.OcrContains }) { reusedRois.Add(element.When.Source); }
                continue;
            }

            string id = Unique(element.Id, elementIds);
            elementMap[element.Id] = id;
            keepElements.Add(id);
            pending[element.Id] = element;
        }

        // 仍被新增元素或哨兵引用的ROI不能因为复用而丢掉
        HashSet<string> stillNeeded = new(StringComparer.Ordinal);
        foreach (SemanticElement element in pending.Values)
        {
            if (element.When is { Op: PredicateOp.OcrContains }) { stillNeeded.Add(element.When.Source); }
        }

        foreach (SentinelDef sentinel in plan.AddSentinels ?? [])
        {
            stillNeeded.Add(sentinel.RoiRef);
        }

        Dictionary<string, string> roiMap = new(StringComparer.Ordinal);
        List<RoiDef> addRois = [];
        foreach (RoiDef roi in plan.AddRois ?? [])
        {
            if (reusedRois.Contains(roi.Id) && !stillNeeded.Contains(roi.Id)) { continue; }
            string id = Unique(roi.Id, roiIds);
            roiMap[roi.Id] = id;
            addRois.Add(new RoiDef { Id = id, Pct = roi.Pct });
        }

        Dictionary<string, string> sentinelMap = new(StringComparer.Ordinal);
        List<SentinelDef> addSentinels = [];
        foreach (SentinelDef sentinel in plan.AddSentinels ?? [])
        {
            string id = Unique(sentinel.Id, sentinelIds);
            sentinelMap[sentinel.Id] = id;
            addSentinels.Add(new SentinelDef
            {
                Id = id,
                RoiRef = Map(roiMap, sentinel.RoiRef),
                HsvMin = sentinel.HsvMin,
                HsvMax = sentinel.HsvMax,
                MinRatio = sentinel.MinRatio
            });
        }

        List<SemanticElement> addElements = [];
        foreach (SemanticElement element in pending.Values)
        {
            addElements.Add(new SemanticElement
            {
                Id = elementMap[element.Id],
                Label = element.Label,
                Kind = element.Kind,
                When = element.When is null ? null : Remap(element.When, roiMap, sentinelMap, elementMap),
                State = element.State,
                Status = ExperienceStatus.Hypothesis,
                Origin = element.Origin
            });
        }

        List<string> keepSentinels = [.. baseConfig.CoordinateTable.Sentinels.Select(x => x.Id)];
        keepSentinels.AddRange(addSentinels.Select(x => x.Id));
        List<string> keepRois = [.. baseConfig.CoordinateTable.Rois.Select(x => x.Id)];
        keepRois.AddRange(addRois.Select(x => x.Id));

        List<string> loopOrder = [.. baseConfig.Loop.Select(x => x.Id)];
        List<LoopDef> addLoops = [];
        foreach (LoopDef loop in plan.AddLoops ?? [])
        {
            string id = Unique(loop.Id, loopIds);
            loopOrder.Add(id);
            addLoops.Add(CloneLoop(loop, id, roiMap, sentinelMap, elementMap));
        }

        return new CompilePlan
        {
            KeepElements = keepElements,
            KeepSentinels = keepSentinels,
            KeepRois = keepRois,
            Loops = loopOrder,
            AddRois = addRois,
            AddSentinels = addSentinels,
            AddElements = addElements,
            AddActions = [],
            AddLoops = addLoops
        };
    }

    private static LoopDef CloneLoop(
        LoopDef loop,
        string id,
        IReadOnlyDictionary<string, string> roiMap,
        IReadOnlyDictionary<string, string> sentinelMap,
        IReadOnlyDictionary<string, string> elementMap)
    {
        List<BranchDef> branches = [];
        foreach (BranchDef branch in loop.Branches)
        {
            branches.Add(new BranchDef
            {
                When = branch.When == "else" ? branch.When : Map(elementMap, branch.When),
                Guard = branch.Guard is null ? null : Remap(branch.Guard, roiMap, sentinelMap, elementMap),
                Do = branch.Do,
                ClickTarget = Map(elementMap, branch.ClickTarget),
                Expect = [.. branch.Expect.Select(x => Remap(x, roiMap, sentinelMap, elementMap))],
                Next = branch.Next
            });
        }

        return new LoopDef
        {
            Id = id,
            Until = loop.Until is null ? null : Remap(loop.Until, roiMap, sentinelMap, elementMap),
            Guards = [.. loop.Guards.Select(x => Remap(x, roiMap, sentinelMap, elementMap))],
            Progress = loop.Progress is null ? null : new ProgressDef
            {
                Expect = loop.Progress.Expect,
                WindowTicks = loop.Progress.WindowTicks,
                Tol = loop.Progress.Tol
            },
            Branches = branches,
            OnTableMiss = loop.OnTableMiss,
            MaxTicks = loop.MaxTicks,
            EnterSettleTicks = loop.EnterSettleTicks,
            Status = ExperienceStatus.Hypothesis
        };
    }

    // 按谓词类型选对应的id映射，跨类引用不会串
    private static Predicate Remap(
        Predicate predicate,
        IReadOnlyDictionary<string, string> roiMap,
        IReadOnlyDictionary<string, string> sentinelMap,
        IReadOnlyDictionary<string, string> elementMap)
    {
        string source = predicate.Op switch
        {
            PredicateOp.OcrContains => Map(roiMap, predicate.Source),
            PredicateOp.Sentinel or PredicateOp.HsvRange => Map(sentinelMap, predicate.Source),
            _ => Map(elementMap, predicate.Source)
        };

        return new Predicate
        {
            Op = predicate.Op,
            Source = source,
            Text = predicate.Text,
            Value = predicate.Value,
            WindowTicks = predicate.WindowTicks,
            Tol = predicate.Tol,
            Negate = predicate.Negate
        };
    }

    private static string Map(IReadOnlyDictionary<string, string> map, string id) =>
        map.TryGetValue(id, out string? mapped) ? mapped : id;

    private static string Unique(string id, HashSet<string> used)
    {
        string baseId = id.Length == 0 ? "item" : id;
        string candidate = baseId;
        int suffix = 2;
        while (!used.Add(candidate)) { candidate = baseId + "_" + suffix++; }
        return candidate;
    }
}
