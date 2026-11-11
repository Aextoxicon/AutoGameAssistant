using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Tests;

public class TextNormalizerTests
{
    [Theory]
    [InlineData("收 集 4 个 *", "收集4个*")]
    [InlineData("新 建 任 务", "新建任务")]
    [InlineData("行 驶 2 ， 500 米", "行驶2，500米")]
    [InlineData("Game Start", "Game Start")]
    [InlineData("１２３ ＡＢＣ", "123 ABC")]
    public void Normalize_RemovesSpacesInsideCjk(string raw, string expected)
    {
        Assert.Equal(expected, TextNormalizer.Normalize(raw));
    }

    [Fact]
    public void Normalize_CollapsesRepeatedSpaces()
    {
        Assert.Equal("Game Start", TextNormalizer.Normalize("Game   Start"));
    }

    [Theory]
    [InlineData("收 集 4 个", "收集4个")]
    [InlineData("START", "start")]
    [InlineData("A，B", "a,b")]
    [InlineData("任 务。", "任务.")]
    public void Fold_StripsSpacesAndFoldsPunctuation(string raw, string expected)
    {
        Assert.Equal(expected, TextNormalizer.Fold(raw));
    }

    [Fact]
    public void Fold_MakesOcrSpacingIrrelevantForMatching()
    {
        Assert.Equal(TextNormalizer.Fold("继续"), TextNormalizer.Fold("继 续"));
    }
}
