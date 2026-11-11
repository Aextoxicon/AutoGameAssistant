using AutoGameAssistant.Core;

namespace AutoGameAssistant.Tests;

// 长文本输入旁路：@文件读取与单行化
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
}
