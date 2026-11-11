namespace AutoGameAssistant.Contracts;

// 显式路径>PATH>winget包目录，找不到就回退裸名由Process报错
public static class LlamaServerLocator
{
    private static readonly string[] Names = ["llama-server.exe", "llama-server"];

    public static string Resolve(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)
            && (explicitPath.Contains(Path.DirectorySeparatorChar)
                || explicitPath.Contains(Path.AltDirectorySeparatorChar)))
        {
            return explicitPath;
        }

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathEnv.Split(Path.PathSeparator))
        {
            foreach (string name in Names)
            {
                string candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string wingetRoot = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(wingetRoot))
        {
            foreach (string dir in Directory.GetDirectories(wingetRoot, "ggml.llamacpp_*"))
            {
                foreach (string name in Names)
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        return "llama-server";
    }
}
