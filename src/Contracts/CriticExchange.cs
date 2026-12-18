using System.IO;
using System.Text.Json;

namespace AutoGameAssistant.Contracts;

// critic现场包:信息隔离,只含指令/观察/动作轨迹/失败信号,不含plan全文与执行器思维链
public sealed record CriticRequest(
    int Attempt,
    string PlanPath,
    int ExitCode,
    string Error,
    string Path,
    int StepIndex,
    int Iteration,
    string Page,
    IReadOnlyList<AgentOcrLine> OcrLines,
    string Snapshot,
    string SnapshotError,
    IReadOnlyList<string> PriorSteps,
    string Instruction)
{
    public const string FileName = "critic-request.json";

    public static CriticRequest? Load(string path)
    {
        if (!File.Exists(path)) { return null; }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { return null; }
            List<AgentOcrLine> lines = [];
            if (root.TryGetProperty("ocr_lines", out JsonElement ocr) && ocr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement l in ocr.EnumerateArray())
                {
                    lines.Add(new AgentOcrLine(
                        Str(l, "text"), Num(l, "confidence"), Num(l, "x"), Num(l, "y"),
                        Num(l, "width"), Num(l, "height")));
                }
            }
            List<string> prior = [];
            if (root.TryGetProperty("prior_steps", out JsonElement ps) && ps.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement p in ps.EnumerateArray()) { prior.Add(p.GetString() ?? ""); }
            }
            return new CriticRequest(
                Int(root, "attempt"), Str(root, "plan_path"), Int(root, "exit_code"),
                Str(root, "error"), Str(root, "path"), Int(root, "step_index"),
                Int(root, "iteration"), Str(root, "page"), lines,
                Str(root, "snapshot"), Str(root, "snapshot_error"), prior, Str(root, "instruction"));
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
            string? dir = System.IO.Path.GetDirectoryName(path);
            if (dir is not null) { Directory.CreateDirectory(dir); }
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var writer = new Utf8JsonWriter(stream);
            writer.WriteStartObject();
            writer.WriteNumber("attempt", Attempt);
            writer.WriteString("plan_path", PlanPath);
            writer.WriteNumber("exit_code", ExitCode);
            writer.WriteString("error", Error);
            writer.WriteString("path", Path);
            writer.WriteNumber("step_index", StepIndex);
            writer.WriteNumber("iteration", Iteration);
            writer.WriteString("page", Page);
            writer.WriteStartArray("ocr_lines");
            foreach (AgentOcrLine l in OcrLines)
            {
                writer.WriteStartObject();
                writer.WriteString("text", l.Text);
                writer.WriteNumber("confidence", l.Confidence);
                writer.WriteNumber("x", l.X);
                writer.WriteNumber("y", l.Y);
                writer.WriteNumber("width", l.Width);
                writer.WriteNumber("height", l.Height);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("snapshot", Snapshot);
            writer.WriteString("snapshot_error", SnapshotError);
            writer.WriteStartArray("prior_steps");
            foreach (string p in PriorSteps) { writer.WriteStringValue(p); }
            writer.WriteEndArray();
            writer.WriteString("instruction", Instruction);
            writer.WriteEndObject();
        }
        catch
        {
            // 现场包落盘失败不影响主流程
        }
    }

    private static string Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private static int Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

    private static double Num(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double n) ? n : 0;
}
