using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class FuzzyTextMatcherTests
{
    private static readonly AnchorMatchOptions Fuzzy =
        new(AnchorMatchMode.Fuzzy, MaxDistanceRatio: 0.25, MinAnchorLength: 3);

    [Fact]
    public void Matches_ExactSubstring_AlwaysTrue()
    {
        Assert.True(FuzzyTextMatcher.Matches("今日任务完成进度", "任务完成", Fuzzy));
    }

    [Fact]
    public void Matches_SingleCharOcrNoise_StillMatches()
    {
        // 目标4字，行里错一字，归一化距离=1/4<=0.25，仍命中
        Assert.True(FuzzyTextMatcher.Matches("完成仟务", "完成任务", Fuzzy));
    }

    [Fact]
    public void Matches_InsertedChar_StillMatches()
    {
        // 行里插了一个字，滑动窗口仍能找到距离1的等长子串
        Assert.True(FuzzyTextMatcher.Matches("完成任何务", "完成任务", Fuzzy));
    }

    [Fact]
    public void Matches_CjkSpacingAndWidth_StillMatches()
    {
        // 全角/空格差异由TextNormalizer.Match抹平后走模糊
        Assert.True(FuzzyTextMatcher.Matches("完 成 仟 务", "完成任务", Fuzzy));
    }

    [Fact]
    public void Matches_DifferentText_NoMatch()
    {
        Assert.False(FuzzyTextMatcher.Matches("点击取消并退出", "点击确认继续", Fuzzy));
    }

    [Fact]
    public void Matches_ShortAnchor_FallsBackToExactSubstring()
    {
        // 锚点2字低于最小长度，回退确定性子串，不放大误报
        Assert.True(FuzzyTextMatcher.Matches("继续", "继续", Fuzzy));
        Assert.False(FuzzyTextMatcher.Matches("取消", "继续", Fuzzy));
    }

    [Fact]
    public void Matches_EmptyInput_NoMatch()
    {
        Assert.False(FuzzyTextMatcher.Matches("", "继续", Fuzzy));
        Assert.False(FuzzyTextMatcher.Matches("继续", "", Fuzzy));
    }

    [Fact]
    public void Matches_LineShorterThanTarget_NoMatch()
    {
        Assert.False(FuzzyTextMatcher.Matches("继续", "点击确认继续", Fuzzy));
    }

    [Fact]
    public void Matches_StricterThreshold_RejectsBorderline()
    {
        // 距离比例正好0.25，严格阈值0.2应拒绝
        var strict = new AnchorMatchOptions(AnchorMatchMode.Fuzzy, MaxDistanceRatio: 0.2, MinAnchorLength: 3);
        Assert.False(FuzzyTextMatcher.Matches("完成仟务", "完成任务", strict));
    }
}
