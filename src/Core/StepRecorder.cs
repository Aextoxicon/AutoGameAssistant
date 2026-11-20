using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core;

// 动作+锚点文字（空串=只按键）+匹配到的行文字+该行框（帧占比）
public sealed record RecordedStep(string Verb, string AnchorText, string Label, double[] Pct);

// 把录到的步骤攒成可编译的plan
// 带锚点的步骤各占一个分支，纯按键的步骤落到else兜底
public static class StepRecorder
{
    public const string LoopId = "recorded";

    public static CompilePlan BuildPlan(IReadOnlyList<RecordedStep> steps)
    {
        List<RoiDef> rois = [];
        List<SemanticElement> elements = [];
        List<BranchDef> branches = [];
        string? keyboardVerb = null;
        int index = 0;

        foreach (RecordedStep step in steps)
        {
            index++;
            if (step.AnchorText.Length == 0)
            {
                keyboardVerb ??= step.Verb;
                continue;
            }

            string id = $"text_step{index}_{step.Verb}";
            string roiId = id + "_roi";
            rois.Add(new RoiDef { Id = roiId, Pct = step.Pct });
            elements.Add(new SemanticElement
            {
                Id = id,
                Label = step.Label,
                Kind = SemanticKind.Text,
                When = new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Source = roiId,
                    Text = step.Label
                },
                State = State.Success,
                Status = ExperienceStatus.Hypothesis,
                Origin = ConfigOrigin.ModelGenerated
            });
            branches.Add(new BranchDef
            {
                When = id,
                Guard = new Predicate { Op = PredicateOp.SignalPresent, Source = id },
                Do = step.Verb,
                ClickTarget = id,
                Next = Decision.SameLoop
            });
        }

        // 没有纯按键步骤就挂起，不乱动
        branches.Add(keyboardVerb is null
            ? new BranchDef { When = "else", Next = "suspend" }
            : new BranchDef { When = "else", Do = keyboardVerb, Next = Decision.SameLoop });

        return new CompilePlan
        {
            Loops = [LoopId],
            AddRois = rois,
            AddElements = elements,
            AddLoops =
            [
                new LoopDef
                {
                    Id = LoopId,
                    Branches = branches,
                    OnTableMiss = "suspend",
                    MaxTicks = 600,
                    EnterSettleTicks = 1,
                    Status = ExperienceStatus.Hypothesis
                }
            ]
        };
    }
}
