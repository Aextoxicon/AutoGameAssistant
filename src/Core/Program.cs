using System.Text;

namespace AutoGameAssistant.Core;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        // 输入也要UTF-8，否则交互模式读中文按GBK解码成乱码
        try { Console.InputEncoding = Encoding.UTF8; }
        catch (IOException) { }
        return Bootstrap.Run(args);
    }
}
