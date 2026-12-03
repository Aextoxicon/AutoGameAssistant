using AutoGameAssistant.Core;

namespace AutoGameAssistant.Tests;

// @文件读取与单行化
public class TextInputTests
{
    [Fact]
    public void TryResolve_ReadsRelativeFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "aga-text-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "goal.txt"), "去多人联赛\n点击做好准备");
            bool handled = TextInput.TryResolve("@goal.txt", root, out string text, out string error);

            Assert.True(handled);
            Assert.Equal("", error);
            Assert.Contains("去多人联赛", text);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TryResolve_MissingFile_ReportsError()
    {
        TextInput.TryResolve("@nope.txt", AppContext.BaseDirectory, out _, out string error);

        Assert.Contains("不存在", error);
    }

    [Fact]
    public void TryResolve_DirectiveWithoutTarget_ReportsError()
    {
        TextInput.TryResolve("@", AppContext.BaseDirectory, out _, out string error);

        Assert.NotEqual("", error);
    }

    [Fact]
    public void IsDirective_OnlyAtPrefix()
    {
        Assert.True(TextInput.IsDirective("@clip"));
        Assert.False(TextInput.IsDirective("去多人模式"));
        Assert.False(TextInput.IsDirective(" a@b"));
    }

    [Fact]
    public void ToSingleLine_CollapsesWhitespace()
    {
        Assert.Equal("去多人联赛 点击做好准备 1s 滚动", TextInput.ToSingleLine("  去多人联赛\n\n点击做好准备\t1s  滚动  "));
    }

    [Theory]
    [InlineData("> aga --init asphalt --template template.json", true)]
    [InlineData("选择(0退出,h帮助,s导出脚本): 9", true)]
    [InlineData("按回车返回菜单,q退出:", true)]
    [InlineData("配置校验失败，共 1 项 退出码 76", true)]
    [InlineData("去多人联赛，点击做好准备", false)]
    public void LooksLikeTranscript_DetectsTerminalDump(string text, bool expected)
    {
        Assert.Equal(expected, TextInput.LooksLikeTranscript(text));
    }

    [Fact]
    public void Preview_TruncatesAndFlattens()
    {
        Assert.Equal("a b c", TextInput.Preview("a\nb  c", 10));
        Assert.Equal("abc...", TextInput.Preview("abcdef", 3));
    }

    [Fact]
    public void Judge_TranscriptIsRejected()
    {
        Assert.Equal(LongTextVerdict.Transcript, TextInput.Judge("选择(0退出,h帮助,s导出脚本): 9"));
    }

    [Fact]
    public void Judge_TooLongNeedsConfirm()
    {
        Assert.Equal(LongTextVerdict.TooLong, TextInput.Judge(new string('字', TextInput.MaxChars + 1)));
    }

    [Fact]
    public void Judge_NormalGoalIsOk()
    {
        Assert.Equal(LongTextVerdict.Ok, TextInput.Judge("去多人联赛，点击做好准备"));
    }

    [Fact]
    public void Judge_GarbledQuestionMarksIsRejected()
    {
        Assert.Equal(LongTextVerdict.Garbled, TextInput.Judge("????????????????????"));
    }

    [Fact]
    public void Judge_NormalTextWithOneQuestionMarkIsOk()
    {
        Assert.Equal(LongTextVerdict.Ok, TextInput.Judge("点击做好准备然后继续?"));
    }
}
