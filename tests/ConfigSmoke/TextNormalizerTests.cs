using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Tests;

public class TextNormalizerTests
{
    [Fact]
    public void Normalize_RemovesSpacesInsideCjk()
    {
        (string Raw, string Expected)[] cases =
        [
            ("收 集 4 个 *", "收集4个*"),
            ("新 建 任 务", "新建任务"),
            ("行 驶 2 ， 500 米", "行驶2，500米"),
            ("Game Start", "Game Start"),
            ("１２３ ＡＢＣ", "123 ABC"),
            ("Game   Start", "Game Start")
        ];
        foreach ((string raw, string expected) in cases)
        {
            Assert.Equal(expected, TextNormalizer.Normalize(raw));
        }
    }

    [Fact]
    public void Fold_StripsSpacesAndFoldsPunctuation()
    {
        (string Raw, string Expected)[] cases =
        [
            ("收 集 4 个", "收集4个"),
            ("START", "start"),
            ("A，B", "a,b"),
            ("任 务。", "任务."),
            ("继 续", "继续")
        ];
        foreach ((string raw, string expected) in cases)
        {
            Assert.Equal(expected, TextNormalizer.Fold(raw));
        }
    }

    [Fact]
    public void Match_HandlesSpacingAndMixedLines()
    {
        Assert.Equal(TextNormalizer.Match("生涯模式"), TextNormalizer.Match("生 涯 模 式"));
        Assert.Equal(TextNormalizer.Match("生涯模式"), TextNormalizer.Match("生 涯模式"));
        Assert.Equal("准备ready", TextNormalizer.Match("准备 READY"));
        Assert.Equal("gamestart", TextNormalizer.Match("Game Start"));
    }

    [Fact]
    public void CollapseCjkSpaces_HandlesWhitespace()
    {
        (string Raw, string Expected)[] cases =
        [
            ("新 建 任 务", "新建任务"),
            ("　收 集　四 个　", "收集四个"),
            ("任 务 ", "任务"),
            ("  ", ""),
            ("", ""),
            ("准备 READY", "准备 READY"),
            ("Game Start", "Game Start"),
            ("HP 100/100", "HP 100/100")
        ];
        foreach ((string raw, string expected) in cases)
        {
            Assert.Equal(expected, TextNormalizer.CollapseCjkSpaces(raw));
        }
    }

    [Fact]
    public void Levenshtein_ComputesEditDistance()
    {
        (string A, string B, int Expected)[] cases =
        [
            ("abc", "abc", 0),
            ("abc", "abd", 1),
            ("abc", "", 3),
            ("", "abc", 3),
            ("波浪变形方法", "波泪壹方法", 3)
        ];
        foreach ((string a, string b, int expected) in cases)
        {
            Assert.Equal(expected, TextNormalizer.Levenshtein(a, b));
        }
    }
}
