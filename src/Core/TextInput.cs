using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core;

// 长文本输入旁路：@clip读剪贴板、@路径读UTF-8文本，绕开控制台输入编码
// 控制台按终端喂入的字节解码，中文常被替换成占位符，读文件/剪贴板不经过这层
public static class TextInput
{
    public static bool IsDirective(string input) => input.StartsWith('@');

    // 解析@指令，读到内容返回true并out text；无法解析返回false让调用方按普通文本处理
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
