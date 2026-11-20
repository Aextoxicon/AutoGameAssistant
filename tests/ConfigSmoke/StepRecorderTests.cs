using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using Xunit;

namespace AutoGameAssistant.Tests;

// 带锚点的各占分支，纯按键的落else兜底
public class StepRecorderTests
{
    [Fact]
    public void BuildPlan_AnchoredSteps_BecomeOrderedBranches()
    {
        CompilePlan plan = StepRecorder.BuildPlan(
        [
            new RecordedStep("confirm", "做好准备", "做好准备", [0.8, 0.8, 0.06, 0.03]),
            new RecordedStep("confirm", "排行榜", "排行榜", [0.2, 0.5, 0.06, 0.03])
        ]);

        Assert.Equal(["recorded"], plan.Loops);
        Assert.Equal(2, plan.AddElements.Count);
        Assert.Equal(2, plan.AddRois.Count);

        LoopDef loop = Assert.Single(plan.AddLoops);
        Assert.Equal(3, loop.Branches.Count);
        Assert.Equal("text_step1_confirm", loop.Branches[0].When);
        Assert.Equal("text_step1_confirm", loop.Branches[0].ClickTarget);
        Assert.Equal("confirm", loop.Branches[0].Do);
        Assert.Equal("text_step2_confirm", loop.Branches[1].When);
        Assert.Equal("else", loop.Branches[2].When);
        Assert.Equal("suspend", loop.Branches[2].Next);
    }

    [Fact]
    public void BuildPlan_ElementAnchorIsTheRecordedText()
    {
        CompilePlan plan = StepRecorder.BuildPlan(
            [new RecordedStep("confirm", "做好准备", "做好准备", [0.8, 0.8, 0.06, 0.03])]);

        SemanticElement element = Assert.Single(plan.AddElements);
        Assert.Equal("做好准备", element.When!.Text);
        Assert.Equal("text_step1_confirm_roi", element.When.Source);
        Assert.Equal(PredicateOp.OcrContains, element.When.Op);
        Assert.Equal("text_step1_confirm_roi", Assert.Single(plan.AddRois).Id);
    }

    // 纯按键的步骤没有锚点，落到else分支执行
    [Fact]
    public void BuildPlan_KeyOnlyStep_GoesToElseBranch()
    {
        CompilePlan plan = StepRecorder.BuildPlan(
            [new RecordedStep("dodge", "", "", [])]);

        Assert.Empty(plan.AddElements);
        LoopDef loop = Assert.Single(plan.AddLoops);
        BranchDef fallback = Assert.Single(loop.Branches);
        Assert.Equal("else", fallback.When);
        Assert.Equal("dodge", fallback.Do);
        Assert.Equal("same_loop", fallback.Next);
    }

    // 没有纯按键步骤时else不乱动，直接挂起
    [Fact]
    public void BuildPlan_WithoutKeyStep_ElseSuspends()
    {
        CompilePlan plan = StepRecorder.BuildPlan(
            [new RecordedStep("confirm", "做好准备", "做好准备", [0.8, 0.8, 0.06, 0.03])]);

        LoopDef loop = Assert.Single(plan.AddLoops);
        BranchDef fallback = loop.Branches[^1];
        Assert.Equal("else", fallback.When);
        Assert.Equal("", fallback.Do);
        Assert.Equal("suspend", fallback.Next);
    }
}
