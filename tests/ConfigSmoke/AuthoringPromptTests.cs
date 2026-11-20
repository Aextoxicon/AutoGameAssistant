using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Tests;

// 优先取模板带的，缺失时回退内置
public class AuthoringPromptTests
{
    [Fact]
    public void Resolve_UsesEmbeddedPrompt()
    {
        string json = "{\"_schema_notes\":{\"_authoring_prompt\":\"自定义说明\"}}";

        Assert.Equal("自定义说明", AuthoringPrompt.Resolve(json));
    }

    [Fact]
    public void Resolve_FallsBackToDefault()
    {
        Assert.Equal(AuthoringPrompt.Default, AuthoringPrompt.Resolve("{\"_schema_notes\":{}}"));
        Assert.Equal(AuthoringPrompt.Default, AuthoringPrompt.Resolve(""));
        Assert.Equal(AuthoringPrompt.Default, AuthoringPrompt.Resolve("not json"));
    }

    [Fact]
    public void Template_CarriesAuthoringPrompt()
    {
        string json = File.ReadAllText(FindRepoTemplate());

        Assert.Contains("\"_authoring_prompt\"", json);
        string prompt = AuthoringPrompt.Resolve(json);
        Assert.Contains("CompilePlan", prompt);
        Assert.Contains("keep_*", prompt);
    }

    // 提示词漏写until结构时，模型会输出until:""导致整份plan解析失败
    [Fact]
    public void Default_DefinesUntilAsPredicateObject()
    {
        Assert.Contains("until:{op:", AuthoringPrompt.Default);
        Assert.Contains("loops：最终执行", AuthoringPrompt.Default);
    }

    private static string FindRepoTemplate()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", "template.json");
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到 config/template.json");
    }
}
