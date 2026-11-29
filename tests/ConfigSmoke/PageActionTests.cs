using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Mcp;

namespace AutoGameAssistant.Tests;

public class PageActionTests
{
    [Fact]
    public void Compile_AsphaltDailyRewardPlan_Succeeds()
    {
        string path = TestPaths.Find("config", "asphalt.daily-reward.plan.json");
        PageActionCompileResult result = PageActionCompiler.Compile(File.ReadAllText(path));

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("Asphalt", result.Plan!.Window);
        Assert.Equal("event_list", result.Plan.Loop!.Page);
        Assert.Contains(result.Plan.Pages, x => x.Key == "detail");
    }

    [Fact]
    public void Compile_UnknownExpectPage_Fails()
    {
        const string json = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] } },
          "start_steps": [
            { "action": "click", "anchor": "Start", "expect": "missing" }
          ]
        }
        """;

        PageActionCompileResult result = PageActionCompiler.Compile(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, x => x.Contains("expect"));
    }

    [Fact]
    public void PageActionJson_IncludesItems()
    {
        PageActionResult result = new(true, 1, [new PageActionItem(1, "card", "completed")], "no_new_items");

        string json = McpServer.PageActionJson(result);

        Assert.Contains("\"items\"", json);
        Assert.Contains("\"status\":\"completed\"", json);
    }
}
