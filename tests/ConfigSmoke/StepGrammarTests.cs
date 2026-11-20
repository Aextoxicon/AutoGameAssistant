using AutoGameAssistant.Contracts;
using Xunit;

namespace AutoGameAssistant.Tests;

// verb与anchor都按本帧枚举，越界/造词在语法层被拒绝
public class StepGrammarTests
{
    private const string Bs = "\\";

    [Fact]
    public void Build_EnumeratesVerbsWithEscapedQuotes()
    {
        string grammar = StepGrammar.Build(["confirm", "dodge"], ["做好准备"]);

        // GBNF的引号是分隔符，verb的JSON引号必须以转义形式进字面量
        Assert.Contains($"verb ::= \"{Bs}\"confirm{Bs}\"\" | \"{Bs}\"dodge{Bs}\"\"", grammar);
    }

    [Fact]
    public void Build_EnumeratesAnchorTextsWithEmptyForKeyOnly()
    {
        string grammar = StepGrammar.Build(["confirm"], ["做好准备", "排行榜"]);

        // 空串候选（只按键）按可用行顺序枚举，JSON引号转义
        Assert.Contains($"anchor ::= \"{Bs}\"{Bs}\"\" | \"{Bs}\"做好准备{Bs}\"\" | \"{Bs}\"排行榜{Bs}\"\"", grammar);
        Assert.DoesNotContain("不存在的行", grammar);
    }

    [Fact]
    public void Build_HasNoInterpolationPlaceholderLeft()
    {
        string grammar = StepGrammar.Build(["confirm"], ["做好准备"]);

        Assert.DoesNotContain("VERBS", grammar);
        Assert.DoesNotContain("ANCHORS", grammar);
    }

    [Fact]
    public void Build_EmptyScreen_AllowsOnlyKeyOnlyAnchor()
    {
        string grammar = StepGrammar.Build(["confirm"], []);

        Assert.Contains($"anchor ::= \"{Bs}\"{Bs}\"\"", grammar);
    }

    [Fact]
    public void UsableLines_FiltersAndDedups()
    {
        string longLine = new string('长', StepGrammar.MaxAnchorLength + 1);
        IReadOnlyList<string> usable = StepGrammar.UsableLines(
            ["做好准备", "", " 排行榜 ", "排行榜", longLine, "有\t控制"]);

        Assert.Equal(["做好准备", "排行榜"], usable);
    }
}
