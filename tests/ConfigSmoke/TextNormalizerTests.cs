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

    [Fact]
    public void Match_IsSymmetricAcrossCjkSpacing()
    {
        // IR里写的文本与OCR读出的文本走同一套规则，带不带空格都该匹配上
        Assert.Equal(TextNormalizer.Match("生涯模式"), TextNormalizer.Match("生 涯 模 式"));
        Assert.Equal(TextNormalizer.Match("生涯模式"), TextNormalizer.Match("生 涯模式"));
    }

    [Fact]
    public void Match_HandlesMixedLines()
    {
        Assert.Equal("准备ready", TextNormalizer.Match("准备 READY"));
        Assert.Equal("gamestart", TextNormalizer.Match("Game Start"));
    }

    [Theory]
    [InlineData("新 建 任 务", "新建任务")]
    [InlineData("　收 集　四 个　", "收集四个")]
    [InlineData("任 务 ", "任务")]
    [InlineData("  ", "")]
    public void CollapseCjkSpaces_RemovesAllWhitespaceOnPureCjkLine(string raw, string expected)
    {
        Assert.Equal(expected, TextNormalizer.CollapseCjkSpaces(raw));
    }

    [Theory]
    [InlineData("准备 READY", "准备 READY")]
    [InlineData("Game Start", "Game Start")]
    [InlineData("HP 100/100", "HP 100/100")]
    public void CollapseCjkSpaces_KeepsMixedLineUntouched(string raw, string expected)
    {
        Assert.Equal(expected, TextNormalizer.CollapseCjkSpaces(raw));
    }

    [Fact]
    public void CollapseCjkSpaces_EmptyStaysEmpty()
    {
        Assert.Equal("", TextNormalizer.CollapseCjkSpaces(""));
    }

    [Theory]
    [InlineData("abc", "abc", 0)]
    [InlineData("abc", "abd", 1)]
    [InlineData("abc", "", 3)]
    [InlineData("", "abc", 3)]
    [InlineData("波浪变形方法", "波泪壹方法", 3)]
    public void Levenshtein_ComputesEditDistance(string a, string b, int expected)
    {
        Assert.Equal(expected, TextNormalizer.Levenshtein(a, b));
    }
}
