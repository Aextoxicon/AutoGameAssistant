using System.Text;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Core.Config;

// OCR命中锚点补pct，未命中不造假坐标
public static class NominationTranslator
{
    private const string LoopId = "nomination";
    private const int MaxTicks = 600;

    public static NominationTranslation Translate(
        NominationDraft draft,
        IReadOnlyList<OcrLine> ocrLines,
        int frameWidth,
        int frameHeight)
    {
        List<UnresolvedAnchor> unresolved = [];
        if (frameWidth <= 0 || frameHeight <= 0)
        {
            foreach (NominationStep step in Ordered(draft))
            {
                unresolved.Add(new UnresolvedAnchor(
                    step.Order, step.Name, step.AnchorText, step.Confidence));
            }
            return new NominationTranslation(new CompilePlan(), unresolved);
        }

        Dictionary<string, RoiDef> rois = new(StringComparer.Ordinal);
        Dictionary<string, SemanticElement> elements = new(StringComparer.Ordinal);
        Dictionary<string, string> byAnchor = new(StringComparer.Ordinal);
        HashSet<string> usedIds = new(StringComparer.Ordinal);
        List<string> chain = [];

        foreach (NominationStep step in Ordered(draft))
        {
            string anchor = TextNormalizer.Fold(step.AnchorText);
            if (anchor.Length == 0)
            {
                unresolved.Add(new UnresolvedAnchor(
                    step.Order, step.Name, step.AnchorText, step.Confidence));
                continue;
            }

            if (byAnchor.TryGetValue(anchor, out string? known))
            {
                if (!chain.Contains(known, StringComparer.Ordinal)) { chain.Add(known); }
                continue;
            }

            OcrLine? hit = null;
            foreach (OcrLine line in ocrLines)
            {
                if (TextNormalizer.Fold(line.Text).Contains(anchor, StringComparison.Ordinal))
                {
                    hit = line;
                    break;
                }
            }

            if (hit is null)
            {
                unresolved.Add(new UnresolvedAnchor(
                    step.Order, step.Name, step.AnchorText, step.Confidence));
                continue;
            }

            string id = UniqueId(step.Name, usedIds);
            string roiId = id + "_roi";
            rois[roiId] = new RoiDef
            {
                Id = roiId,
                Pct = ToPct(hit.Value.Box, frameWidth, frameHeight)
            };
            elements[id] = new SemanticElement
            {
                Id = id,
                Label = step.Name,
                Kind = SemanticKind.Text,
                When = new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Source = roiId,
                    Text = step.AnchorText.Trim()
                },
                State = State.Success,
                Status = ExperienceStatus.Hypothesis,
                Origin = ConfigOrigin.ModelGenerated
            };
            byAnchor[anchor] = id;
            chain.Add(id);
        }

        List<LoopDef> loops = chain.Count == 0 ? [] : [BuildLoop(chain)];
        CompilePlan plan = new()
        {
            AddRois = [.. rois.Values],
            AddElements = [.. elements.Values],
            AddLoops = loops,
            Loops = loops.Count == 0 ? [] : [LoopId]
        };
        return new NominationTranslation(plan, unresolved);
    }

    // 命中链最后一个元素作终点，前面的元素出现即点它
    private static LoopDef BuildLoop(IReadOnlyList<string> chain)
    {
        List<BranchDef> branches = [];
        for (int i = 0; i < chain.Count - 1; i++)
        {
            branches.Add(new BranchDef
            {
                When = chain[i],
                Guard = new Predicate
                {
                    Op = PredicateOp.SignalPresent,
                    Source = chain[i]
                },
                Do = "confirm",
                ClickTarget = chain[i],
                Next = "same_loop"
            });
        }

        branches.Add(new BranchDef { When = "else", Next = "exit" });
        return new LoopDef
        {
            Id = LoopId,
            Until = new Predicate
            {
                Op = PredicateOp.SignalPresent,
                Source = chain[^1]
            },
            Branches = branches,
            MaxTicks = MaxTicks,
            Status = ExperienceStatus.Hypothesis
        };
    }

    private static IEnumerable<NominationStep> Ordered(NominationDraft draft) =>
        draft.Steps.OrderBy(x => x.Order);

    private static string UniqueId(string name, HashSet<string> used)
    {
        string baseId = ToId(name);
        string id = baseId;
        int suffix = 2;
        while (!used.Add(id)) { id = baseId + "_" + suffix++; }
        return id;
    }

    private static string ToId(string name)
    {
        StringBuilder sb = new();
        foreach (char raw in name.ToLowerInvariant())
        {
            char c = raw is >= 'a' and <= 'z' or >= '0' and <= '9' ? raw : '_';
            if (c == '_' && (sb.Length == 0 || sb[^1] == '_')) { continue; }
            sb.Append(c);
        }

        string id = sb.ToString().Trim('_');
        if (id.Length == 0) { return "element"; }
        return id[0] is >= 'a' and <= 'z' ? id : "element_" + id;
    }

    private static double[] ToPct(OcrBox box, int frameWidth, int frameHeight)
    {
        double x = Math.Clamp(Math.Round(box.X / frameWidth, 4), 0, 1);
        double y = Math.Clamp(Math.Round(box.Y / frameHeight, 4), 0, 1);
        double w = Math.Clamp(Math.Round(box.Width / frameWidth, 4), 0.0001, 1 - x);
        double h = Math.Clamp(Math.Round(box.Height / frameHeight, 4), 0.0001, 1 - y);
        return [x, y, w, h];
    }
}
