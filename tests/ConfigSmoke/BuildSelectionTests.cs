using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

// compile-ir未显式指定维度时的保守默认：保留源配置全部
public class BuildSelectionTests
{
    private static GameConfig Config()
    {
        LoadResult load = ConfigLoader.Load(FindRepoExample());
        Assert.True(load.Success, string.Join("; ", load.Errors));
        return load.Config!;
    }

    private static string FindRepoExample()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", ConfigInitializer.ExampleName);
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"找不到 {ConfigInitializer.ExampleName}");
    }

    private static CompilePlanOptions Empty => new(null, null, null, null, null, null);

    [Fact]
    public void BuildSelection_NoOptions_KeepsEverythingInSourceOrder()
    {
        GameConfig config = Config();
        IrSelection selection = Bootstrap.BuildSelection(Empty, config);

        Assert.Equal(config.SemanticTable.Select(x => x.Id), selection.KeepElements);
        Assert.Equal(config.CoordinateTable.Sentinels.Select(x => x.Id), selection.KeepSentinels);
        Assert.Equal(config.CoordinateTable.Rois.Select(x => x.Id), selection.KeepRois);
        Assert.Equal(config.Loop.Select(x => x.Id), selection.LoopOrder);
    }

    [Fact]
    public void BuildSelection_ExplicitLoops_OverridesDefaultOrder()
    {
        GameConfig config = Config();
        CompilePlanOptions plan = new(null, null, null, null, null, "navigate");
        IrSelection selection = Bootstrap.BuildSelection(plan, config);

        Assert.Equal(["navigate"], selection.LoopOrder);
        Assert.Equal(config.SemanticTable.Select(x => x.Id), selection.KeepElements);
    }

    [Fact]
    public void BuildSelection_ExplicitKeep_TrimsOnlyThatDimension()
    {
        GameConfig config = Config();
        CompilePlanOptions plan = new(null, null, "enemy_hp_bar", null, null, null);
        IrSelection selection = Bootstrap.BuildSelection(plan, config);

        Assert.Equal(["enemy_hp_bar"], selection.KeepElements);
        Assert.Equal(config.Loop.Select(x => x.Id), selection.LoopOrder);
        Assert.Equal(config.CoordinateTable.Rois.Select(x => x.Id), selection.KeepRois);
    }
}
