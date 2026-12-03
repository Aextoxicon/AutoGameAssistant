using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

// 复用锚点，避让重名，保留已有内容
public class PlanMergerTests
{
    private static GameConfig Base()
    {
        GameConfig config = new();
        config.CoordinateTable.Rois.Add(new RoiDef { Id = "start_roi", Pct = [0.1, 0.1, 0.1, 0.1] });
        config.SemanticTable.Add(new SemanticElement
        {
            Id = "start",
            Label = "开始",
            When = new Predicate { Op = PredicateOp.OcrContains, Source = "start_roi", Text = "开始" }
        });
        config.Loop.Add(new LoopDef { Id = "main" });
        return config;
    }

    [Fact]
    public void Merge_ReusesExistingAnchor_AndKeepsBase()
    {
        GameConfig baseConfig = Base();
        CompilePlan plan = new()
        {
            AddRois = [new RoiDef { Id = "start_roi", Pct = [0.2, 0.2, 0.1, 0.1] }],
            AddElements =
            [
                new SemanticElement
                {
                    Id = "start",
                    Label = "开始",
                    When = new Predicate { Op = PredicateOp.OcrContains, Source = "start_roi", Text = "开始" }
                }
            ],
            AddLoops = [new LoopDef { Id = "nomination" }],
            Loops = ["nomination"]
        };

        CompilePlan merged = PlanMerger.Merge(plan, baseConfig);

        Assert.Empty(merged.AddElements);
        Assert.Empty(merged.AddRois);
        Assert.Contains("start", merged.KeepElements);
        Assert.Contains("start_roi", merged.KeepRois);
        Assert.Equal(["main", "nomination"], merged.Loops);
    }

    [Fact]
    public void Merge_RenamesCollidingIds_AndRemapsReferences()
    {
        GameConfig baseConfig = Base();
        CompilePlan plan = new()
        {
            AddRois = [new RoiDef { Id = "start_roi", Pct = [0.3, 0.3, 0.1, 0.1] }],
            AddElements =
            [
                new SemanticElement
                {
                    Id = "start",
                    Label = "另一个",
                    When = new Predicate { Op = PredicateOp.OcrContains, Source = "start_roi", Text = "另一个" }
                }
            ],
            AddLoops =
            [
                new LoopDef
                {
                    Id = "main",
                    Until = new Predicate { Op = PredicateOp.SignalPresent, Source = "start" },
                    Branches =
                    [
                        new BranchDef
                        {
                            When = "start",
                            Guard = new Predicate { Op = PredicateOp.SignalPresent, Source = "start" },
                            ClickTarget = "start",
                            Next = "same_loop"
                        }
                    ]
                }
            ],
            Loops = ["main"]
        };

        CompilePlan merged = PlanMerger.Merge(plan, baseConfig);

        RoiDef roi = Assert.Single(merged.AddRois);
        Assert.Equal("start_roi_2", roi.Id);

        SemanticElement element = Assert.Single(merged.AddElements);
        Assert.Equal("start_2", element.Id);
        Assert.Equal("start_roi_2", element.When!.Source);

        LoopDef loop = Assert.Single(merged.AddLoops);
        Assert.Equal("main_2", loop.Id);
        Assert.Equal("start_2", loop.Until!.Source);
        Assert.Equal("start_2", loop.Branches[0].When);
        Assert.Equal("start_2", loop.Branches[0].ClickTarget);
        Assert.Equal("start_2", loop.Branches[0].Guard!.Source);
        Assert.Equal(["main", "main_2"], merged.Loops);
    }

    [Fact]
    public void DropReplacedLoops_ReplacesSameIdOnly()
    {
        GameConfig baseConfig = Base();
        CompilePlan plan = new()
        {
            AddLoops = [new LoopDef { Id = "main" }, new LoopDef { Id = "nomination" }]
        };

        PlanMerger.DropReplacedLoops(baseConfig, plan);

        Assert.Empty(baseConfig.Loop);
    }

    [Fact]
    public void DropReplacedLoops_KeepsOtherLoops()
    {
        GameConfig baseConfig = Base();
        CompilePlan plan = new() { AddLoops = [new LoopDef { Id = "nomination" }] };

        PlanMerger.DropReplacedLoops(baseConfig, plan);

        Assert.Single(baseConfig.Loop);
        Assert.Equal("main", baseConfig.Loop[0].Id);
    }

    [Fact]
    public void Merge_EmptyPlan_KeepsBaseUntouched()
    {
        GameConfig baseConfig = Base();

        CompilePlan merged = PlanMerger.Merge(new CompilePlan(), baseConfig);

        Assert.Equal(["start"], merged.KeepElements);
        Assert.Equal(["start_roi"], merged.KeepRois);
        Assert.Equal(["main"], merged.Loops);
        Assert.Empty(merged.AddElements);
        Assert.Empty(merged.AddLoops);
    }
}
