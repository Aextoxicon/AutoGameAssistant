using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutoGameAssistant.Core.Mcp;

// 断点:每步成功后原子写,supervisor重启子进程时据此跳过已完成步
internal sealed record PlanCheckpoint(
    string PlanHash,
    string Section,
    int StepIndex,
    int Iteration,
    string Page,
    string UpdatedAt)
{
    internal const string SectionStart = "start_steps";
    internal const string SectionLoop = "loop.steps";

    // plan原文参与hash,改过plan的断点一律作废
    public static string Hash(string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();

    public static PlanCheckpoint? Load(string path)
    {
        if (!File.Exists(path)) { return null; }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { return null; }
            string hash = Str(root, "plan_hash");
            string section = Str(root, "section");
            if (hash.Length == 0 || (section != SectionStart && section != SectionLoop)) { return null; }
            return new PlanCheckpoint(
                hash, section,
                Int(root, "step_index"), Math.Max(1, Int(root, "iteration")),
                Str(root, "page"), Str(root, "updated_at"));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string path)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null) { Directory.CreateDirectory(dir); }
            string temp = path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("plan_hash", PlanHash);
                writer.WriteString("section", Section);
                writer.WriteNumber("step_index", StepIndex);
                writer.WriteNumber("iteration", Iteration);
                writer.WriteString("page", Page);
                writer.WriteString("updated_at", UpdatedAt);
                writer.WriteEndObject();
            }
            File.Move(temp, path, true);
        }
        catch
        {
            // 落盘失败不影响主流程
        }
    }

    private static string Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private static int Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)
            ? n : 0;
}

// 执行器的断点参数,path不为空时写断点,resume*不为空时从断点恢复
// CriticPath不为空时失败/挂起写信息隔离现场包
public sealed record CheckpointOptions(
    string? Path = null,
    string? PlanHash = null,
    string? ResumeSection = null,
    int ResumeStepIndex = 0,
    int ResumeIteration = 1,
    string ResumePage = "",
    string? CriticPath = null);
