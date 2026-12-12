using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

public class GlobalSkillTests
{
    [Fact]
    public void Resolve_MatchingSkill_FillsSpatialAndStripsMeta()
    {
        const string json = """
        {
          "meta": {"genre":"Gacha","features":["minimap"]},
          "skills": ["minimap-navigation"],
          "window": "Game",
          "pages": {"home": {"anchors": ["Home"]}}
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join(";", result.Errors));
        Assert.Equal([0, 0, 298, 298], result.Plan!.Spatial!.Roi!);
    }

    [Fact]
    public void Resolve_NonMatchingGenre_SkipsSkill()
    {
        const string json = """
        {
          "meta": {"genre":"Racing","features":["minimap"]},
          "skills": ["minimap-navigation"],
          "window": "Game",
          "pages": {"home": {"anchors": ["Home"]}}
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join(";", result.Errors));
        Assert.Null(result.Plan!.Spatial);
    }

    [Fact]
    public void Resolve_MissingFeature_SkipsSkill()
    {
        const string json = """
        {
          "meta": {"genre":"Gacha","features":[]},
          "skills": ["minimap-navigation"],
          "window": "Game",
          "pages": {"home": {"anchors": ["Home"]}}
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join(";", result.Errors));
        Assert.Null(result.Plan!.Spatial);
    }

    [Fact]
    public void Resolve_PlanWinsOverSkill()
    {
        const string json = """
        {
          "meta": {"genre":"Gacha","features":["minimap"]},
          "skills": ["minimap-navigation"],
          "window": "Game",
          "spatial": {"roi": [5, 5, 5, 5]},
          "pages": {"home": {"anchors": ["Home"]}}
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join(";", result.Errors));
        Assert.Equal([5, 5, 5, 5], result.Plan!.Spatial!.Roi!);
    }

    [Fact]
    public void Resolve_ActionDefaults_FillNavigateStep()
    {
        const string json = """
        {
          "meta": {"genre":"Gacha","features":["minimap"]},
          "skills": ["minimap-navigation"],
          "window": "Game",
          "pages": {"home": {"anchors": ["Home"]}},
          "start_steps": [{"action":"navigate_to","far_threshold_m":50}]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.True(result.Success, string.Join(";", result.Errors));
        PageActionStep step = result.Plan!.StartSteps[0];
        Assert.NotNull(step.GuideBand);
        Assert.Equal(10, step.GuideBand.HMin);
        Assert.Equal([0, 0, 298, 298], step.GuideRoi!);
        Assert.NotNull(step.RingBand);
        Assert.Equal("\\d+(?=m)", step.Readout!.Pattern);
    }

    [Fact]
    public void Compile_SideQuestTravel_UsesGlobalSkill()
    {
        string path = TestPaths.Find("config", "nte", "side-quest-travel.plan.json");

        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join(";", result.Errors));
        Assert.Equal([0, 0, 298, 298], result.Plan!.Spatial!.Roi!);
        PageActionStep nav = result.Plan.StartSteps.Single(s => s.Action == "navigate_to");
        Assert.NotNull(nav.GuideBand);
        Assert.NotNull(nav.RingBand);
        Assert.NotNull(nav.DistanceRoi);
        Assert.Equal("\\d+(?=m)", nav.Readout!.Pattern);
        Assert.Equal(250, nav.TurnDx);
    }
}
