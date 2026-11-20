using System.Text;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Core.Config;

public static class NominationTranslator
{
    private const string LoopId = "nomination";
    private const int MaxTicks = 600;

    private readonly record struct ChainStep(string Id, string Verb, string Loop, bool HasAnchor);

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
        List<ChainStep> chain = [];

        void AddHit(OcrLine hit, string name, string anchorText, string verb, string loop)
        {
            string anchor = TextNormalizer.Fold(anchorText);
            if (!IsUsableAnchor(anchor) || byAnchor.ContainsKey(anchor)) { return; }

            string id = UniqueId(name, usedIds);
            string roiId = id + "_roi";
            rois[roiId] = new RoiDef
            {
                Id = roiId,
                Pct = ToPct(hit.Box, frameWidth, frameHeight)
            };
            elements[id] = new SemanticElement
            {
                Id = id,
                Label = name,
                Kind = SemanticKind.Text,
                When = new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Source = roiId,
                    Text = anchorText.Trim()
                },
                State = State.Success,
                Status = ExperienceStatus.Hypothesis,
                Origin = ConfigOrigin.ModelGenerated
            };
            byAnchor[anchor] = id;
            chain.Add(new ChainStep(id, verb, loop, true));
        }

        // 目标里直接写到的屏幕文字最可靠，命中就只用这些，不再采信模型自由挑行
        List<OcrLine> fromGoal = MatchGoal(draft.Goal, ocrLines);
        if (fromGoal.Count > 0)
        {
            foreach (OcrLine line in fromGoal) { AddHit(line, line.Text.Trim(), line.Text, "confirm", ""); }
        }
        else
        {
            foreach (NominationStep step in Ordered(draft))
            {
                string anchor = TextNormalizer.Fold(step.AnchorText);
                // 空锚点是纯动作步，落成else分支直接发键，不占元素也不造坐标
                if (anchor.Length == 0)
                {
                    chain.Add(new ChainStep("", step.Verb, step.Loop, false));
                    continue;
                }
                if (!IsUsableAnchor(anchor))
                {
                    unresolved.Add(new UnresolvedAnchor(
                        step.Order, step.Name, step.AnchorText, step.Confidence));
                    continue;
                }

                if (byAnchor.TryGetValue(anchor, out string? known))
                {
                    if (!chain.Any(x => x.Id == known))
                    {
                        chain.Add(new ChainStep(known, step.Verb, step.Loop, true));
                    }
                    continue;
                }

                OcrLine? hit = FindHit(anchor, ocrLines);
                if (hit is null)
                {
                    unresolved.Add(new UnresolvedAnchor(
                        step.Order, step.Name, step.AnchorText, step.Confidence));
                    continue;
                }

                AddHit(hit.Value, step.Name, step.AnchorText, step.Verb, step.Loop);
            }
        }

        List<LoopDef> loops = BuildLoops(chain);
        CompilePlan plan = new()
        {
            AddRois = [.. rois.Values],
            AddElements = [.. elements.Values],
            AddLoops = loops,
            Loops = [.. loops.Select(x => x.Id)]
        };
        return new NominationTranslation(plan, unresolved);
    }

    private static List<LoopDef> BuildLoops(IReadOnlyList<ChainStep> chain)
    {
        List<List<ChainStep>> groups = [];
        string current = "";
        foreach (ChainStep step in chain)
        {
            string key = string.IsNullOrWhiteSpace(step.Loop) ? current : step.Loop;
            if (groups.Count == 0 || !string.Equals(key, current, StringComparison.Ordinal))
            {
                groups.Add([]);
                current = key;
            }
            groups[^1].Add(step);
        }

        HashSet<string> usedLoopIds = new(StringComparer.Ordinal);
        List<LoopDef> loops = [];
        for (int g = 0; g < groups.Count; g++)
        {
            List<ChainStep> group = groups[g];
            bool last = g == groups.Count - 1;
            string loopId = string.IsNullOrWhiteSpace(group[0].Loop)
                ? LoopId
                : UniqueId(ToId(group[0].Loop), usedLoopIds);
            if (string.IsNullOrWhiteSpace(group[0].Loop)) { usedLoopIds.Add(loopId); }

            ChainStep? action = null;
            foreach (ChainStep step in group)
            {
                if (!step.HasAnchor) { action = step; break; }
            }
            List<ChainStep> anchors = [.. group.Where(x => x.HasAnchor)];
            List<BranchDef> branches = [];
            Predicate? until = null;

            if (anchors.Count == 0)
            {
                // 段内全是动作步，没有可判的终点信号，靠max_ticks兜底
                branches.Add(new BranchDef
                {
                    When = "else",
                    Do = VerbOf(action!.Value),
                    Next = "same_loop"
                });
            }
            else
            {
                ChainStep tail = anchors[^1];
                if (anchors.Count == 1 && last)
                {
                    until = new Predicate
                    {
                        Op = PredicateOp.SignalPresent,
                        Source = tail.Id,
                        Negate = true
                    };
                    branches.Add(new BranchDef
                    {
                        When = tail.Id,
                        Guard = new Predicate
                        {
                            Op = PredicateOp.SignalPresent,
                            Source = tail.Id
                        },
                        Do = VerbOf(tail),
                        ClickTarget = tail.Id,
                        Next = "same_loop"
                    });
                }
                else
                {
                    for (int i = 0; i < anchors.Count - 1; i++)
                    {
                        ChainStep step = anchors[i];
                        branches.Add(new BranchDef
                        {
                            When = step.Id,
                            Guard = new Predicate
                            {
                                Op = PredicateOp.SignalPresent,
                                Source = step.Id
                            },
                            Do = VerbOf(step),
                            ClickTarget = step.Id,
                            Next = "same_loop"
                        });
                    }

                    if (last)
                    {
                        until = new Predicate
                        {
                            Op = PredicateOp.SignalPresent,
                            Source = tail.Id
                        };
                    }
                    else
                    {
                        // Do留空，IrCompiler重排时改写成下一环id
                        branches.Add(new BranchDef
                        {
                            When = tail.Id,
                            Guard = new Predicate
                            {
                                Op = PredicateOp.SignalPresent,
                                Source = tail.Id
                            },
                            Next = "same_loop"
                        });
                    }
                }

                // 有动作步时else必须同环才会发键，否则保留原跳转语义
                branches.Add(new BranchDef
                {
                    When = "else",
                    Do = action is null ? "" : VerbOf(action.Value),
                    Next = action is not null || !last ? "same_loop" : "exit"
                });
            }
            loops.Add(new LoopDef
            {
                Id = loopId,
                Until = until,
                Branches = branches,
                MaxTicks = MaxTicks,
                Status = ExperienceStatus.Hypothesis
            });
        }

        return loops;
    }

    private static string VerbOf(ChainStep step) =>
        string.IsNullOrWhiteSpace(step.Verb) ? "confirm" : step.Verb;

    private static IEnumerable<NominationStep> Ordered(NominationDraft draft) =>
        draft.Steps.OrderBy(x => x.Order);

    private static List<OcrLine> MatchGoal(string goal, IReadOnlyList<OcrLine> lines)
    {
        string goalFold = TextNormalizer.Fold(goal ?? "");
        if (goalFold.Length == 0) { return []; }

        List<(int Pos, OcrLine Line)> hits = [];
        foreach (OcrLine line in lines)
        {
            string text = TextNormalizer.Fold(line.Text);
            if (text.Length < 2) { continue; }
            int pos = goalFold.IndexOf(text, StringComparison.Ordinal);
            if (pos >= 0) { hits.Add((pos, line)); }
        }

        return [.. hits.OrderBy(x => x.Pos).Select(x => x.Line)];
    }

    // 先精确包含，再退一步按相似度，模型改写用词或OCR个别错字也能对上
    private static OcrLine? FindHit(string anchor, IReadOnlyList<OcrLine> lines)
    {
        foreach (OcrLine line in lines)
        {
            if (TextNormalizer.Fold(line.Text).Contains(anchor, StringComparison.Ordinal)) { return line; }
        }

        if (anchor.Length < 3) { return null; }

        OcrLine? best = null;
        double bestScore = 0;
        foreach (OcrLine line in lines)
        {
            double score = Similarity(anchor, TextNormalizer.Fold(line.Text));
            if (score > bestScore) { bestScore = score; best = line; }
        }

        return bestScore >= 0.6 ? best : null;
    }

    private static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) { return 0; }
        int[,] dp = new int[a.Length + 1, b.Length + 1];
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                dp[i, j] = a[i - 1] == b[j - 1]
                    ? dp[i - 1, j - 1] + 1
                    : Math.Max(dp[i - 1, j], dp[i, j - 1]);
            }
        }

        return (double)dp[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }

    // 单字符或纯数字锚点会命中任意含该字符的行，点中的是随机文字
    private static bool IsUsableAnchor(string folded) =>
        folded.Length >= 2 && folded.Any(char.IsLetter);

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

    private static double[] ToPct(OcrBox box, int frameWidth, int frameHeight) =>
        box.ToPct(frameWidth, frameHeight);
}
