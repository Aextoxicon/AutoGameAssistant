using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core;

// 正常/超长/疑似终端回放/编码坏死
public enum LongTextVerdict
{
    Ok,
    TooLong,
    Transcript,
    Garbled
}

// @clip读剪贴板，@路径读UTF-8文本，绕开控制台输入编码
// 控制台按终端喂入的字节解码，中文常被替换成占位符，读文件/剪贴板不经过这层
public static class TextInput
{
    public static bool IsDirective(string input) => input.StartsWith('@');

    // 解析@指令，读到内容返回true并输出到text，无法解析返回false让调用方按普通文本处理
    public static bool TryResolve(string input, string workDir, out string text, out string error)
    {
        text = "";
        error = "";
        string body = input[1..].Trim();
        if (body.Length == 0)
        {
            error = "@后需要 clip 或文件路径";
            return true;
        }

        if (body is "clip" or "CLIP" or "Clip")
        {
            if (!TryReadClipboard(out text))
            {
                error = "读取剪贴板失败";
                return true;
            }

            if (text.Length == 0)
            {
                error = "剪贴板为空";
                return true;
            }

            return true;
        }

        string path = Path.IsPathRooted(body) ? body : Path.Combine(workDir, body);
        if (!File.Exists(path))
        {
            error = $"文件不存在: {path}";
            return true;
        }

        try
        {
            text = File.ReadAllText(path);
        }
        catch (IOException e)
        {
            error = $"读取失败: {e.Message}";
            return true;
        }

        return true;
    }

    // 多行文本压成单行，连续空白合成一个空格
    public static string ToSingleLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // 命令提示符，菜单，退出码，出现任一即不像一句话目标
    public static bool LooksLikeTranscript(string text) =>
        text.Contains("> aga ", StringComparison.Ordinal)
        || text.Contains("选择(0退出", StringComparison.Ordinal)
        || text.Contains("退出码 ", StringComparison.Ordinal)
        || text.Contains("按回车返回菜单", StringComparison.Ordinal);

    // 终端回放与编码坏死直接拒，超长才询问
    public static LongTextVerdict Judge(string text)
    {
        if (LooksLikeTranscript(text)) { return LongTextVerdict.Transcript; }
        if (LooksGarbled(text)) { return LongTextVerdict.Garbled; }
        return text.Length > MaxChars ? LongTextVerdict.TooLong : LongTextVerdict.Ok;
    }

    // 控制台按错误编码解码时中文会整片变成问号或替换符
    public static bool LooksGarbled(string text)
    {
        if (text.Length < 8) { return false; }
        int bad = 0;
        foreach (char c in text)
        {
            if (c is '?' or '\uFFFD') { bad++; }
        }

        return bad >= 8 && bad * 10 >= text.Length * 3;
    }

    public const int MaxChars = 600;

    public static string Preview(string text, int max)
    {
        string flat = ToSingleLine(text);
        return flat.Length <= max ? flat : flat[..max] + "...";
    }

    private static bool TryReadClipboard(out string text)
    {
        text = "";
        if (!OperatingSystem.IsWindows()) { return false; }
        if (!OpenClipboard(IntPtr.Zero)) { return false; }
        try
        {
            IntPtr handle = GetClipboardData(CfUnicodeText);
            if (handle == IntPtr.Zero) { return false; }
            IntPtr ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) { return false; }
            try
            {
                text = Marshal.PtrToStringUni(ptr) ?? "";
                return true;
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    private const uint CfUnicodeText = 13;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);
}
