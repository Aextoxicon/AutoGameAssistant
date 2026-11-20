namespace AutoGameAssistant.Tests;

// 测试统一从仓库根找夹具，避免每个文件各写一份上溯查找
internal static class TestPaths{
    public const string ExampleName = "game.example.json";
    public const string TemplateName = "template.json";

    public static string Example => Find("config", ExampleName);

    public static string Template => Find("config", TemplateName);

    public static string Manifest => Find("build", "manifest.json");

    // 从测试输出目录向上找仓库根下的相对路径
    public static string Find(params string[] segments)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine([dir.FullName, .. segments]);
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"找不到 {string.Join("/", segments)}");
    }

    public static string TempDir(string prefix) =>
        Path.Combine(Path.GetTempPath(), $"aga-{prefix}-{Guid.NewGuid():N}");
}
