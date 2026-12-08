using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public sealed record InitResult(bool Success, string Path, IReadOnlyList<string> Errors)
{
    public static InitResult Fail(string error) => new(false, "", [error]);
}

// 从模板生成候选池，所有验证状态归零
public static class ConfigInitializer
{
    public const string TemplateName = "template.json";
    public const string ExampleName = "game.example.json";

    public static string FindTemplate(string startDir, string? name = null)
    {
        string fileName = name ?? TemplateName;
        DirectoryInfo? dir = new(startDir);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", fileName);
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }

        return "";
    }

    // 从exe目录向上找config目录，列其中的json作为可选模板
    public static IReadOnlyList<string> ListTemplates(string startDir)
    {
        string? configDir = FindConfigDir(startDir);
        if (configDir is null) { return []; }
        return Directory.GetFiles(configDir, "*.json")
            .Select(path => Path.GetFileName(path)!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    public static string? FindConfigDir(string startDir)
    {
        DirectoryInfo? dir = new(startDir);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config");
            if (Directory.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }

        return null;
    }

    public static InitResult Run(
        string templatePath, string slug, string? displayName, bool force)
    {
        if (!IsValidSlug(slug))
        {
            return InitResult.Fail("游戏标识只允许小写字母、数字、下划线、连字符，且不能以连字符开头");
        }

        if (!File.Exists(templatePath))
        {
            return InitResult.Fail($"模板不存在: {templatePath}");
        }

        string? configDir = Path.GetDirectoryName(templatePath);
        if (configDir is null) { return InitResult.Fail("无法确定模板目录"); }

        string gameDir = Path.Combine(configDir, slug);
        Directory.CreateDirectory(gameDir);
        string outputPath = Path.Combine(gameDir, "game.json");
        if (File.Exists(outputPath) && !force)
        {
            return InitResult.Fail($"已存在: {outputPath}（如需覆盖加 --force）");
        }

        string text;
        try { text = File.ReadAllText(templatePath); }
        catch (IOException e) { return InitResult.Fail($"读取模板失败: {e.Message}"); }

        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException e) { return InitResult.Fail($"模板解析失败: {e.Message}"); }

        if (root is not JsonObject obj) { return InitResult.Fail("模板根节点不是对象"); }

        string gameId = $"urn:autogame:game:{slug}";
        string name = string.IsNullOrWhiteSpace(displayName) ? slug : displayName.Trim();
        if (obj["meta"] is not JsonObject meta) { return InitResult.Fail("模板缺少 meta"); }

        meta["game_id"] = gameId;
        meta["game_name"] = name;
        meta["namespace"] = new JsonArray("urn:autogame:generic", gameId);

        ResetProvenance(obj["provenance"] as JsonObject);
        ResetStatus(obj["semantic_table"] as JsonArray);
        ResetLoopStatus(obj["loop"] as JsonArray);
        ResetExperience(obj["experience"] as JsonArray);

        string output = WriteIndented(obj);
        IReadOnlyList<string> errors = ValidateText(output);
        if (errors.Count > 0) { return new InitResult(false, "", errors); }

        try { File.WriteAllText(outputPath, output + Environment.NewLine, new UTF8Encoding(false)); }
        catch (IOException e) { return InitResult.Fail($"写入失败: {e.Message}"); }

        return new InitResult(true, outputPath, []);
    }

    // 范例里的验证记录属于别的游戏，新的IR全部退回待验证
    private static void ResetProvenance(JsonObject? provenance)
    {
        if (provenance is null) { return; }
        provenance["guide_snapshots"] = new JsonArray();
        provenance["fixtures"] = new JsonArray();
        provenance["gap_report_refs"] = new JsonArray();
        provenance["golden_refs"] = new JsonArray();
        provenance["review_gate"] = "pending";
    }

    private static void ResetStatus(JsonArray? items)
    {
        if (items is null) { return; }
        foreach (JsonNode? node in items)
        {
            if (node is not JsonObject item) { continue; }
            item["status"] = "Hypothesis";
            item["origin"] = "Human";
            item["pass_count"] = 0;
            item["fail_count"] = 0;
        }
    }

    private static void ResetLoopStatus(JsonArray? items)
    {
        if (items is null) { return; }
        foreach (JsonNode? node in items)
        {
            if (node is JsonObject item) { item["status"] = "Hypothesis"; }
        }
    }

    private static void ResetExperience(JsonArray? items)
    {
        if (items is null) { return; }
        foreach (JsonNode? node in items)
        {
            if (node is not JsonObject item) { continue; }
            item["status"] = "Hypothesis";
            item["origin"] = "Human";
            item["pass_count"] = 0;
            item["fail_count"] = 0;
            item["content_hash"] = "";
            item["parent_hash"] = "";
            item["evidence_refs"] = new JsonArray();
        }
    }

    // NativeAOT禁用反射式序列化，手写writer顺带保证中文原样输出而非\uXXXX
    private static string WriteIndented(JsonObject root)
    {
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        using (var writer = new Utf8JsonWriter(stream, options))
        {
            root.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static IReadOnlyList<string> ValidateText(string text)
    {
        GameConfig? config;
        try { config = AgaJson.ParseConfig(text); }
        catch (JsonException e) { return [$"生成内容解析失败: {e.Message}"]; }
        if (config is null) { return ["生成内容为空"]; }
        return ConfigValidator.Validate(config);
    }

    public static bool IsValidSlug(string slug)
    {
        if (string.IsNullOrEmpty(slug) || slug.Length > 64 || slug[0] == '-') { return false; }
        foreach (char c in slug)
        {
            bool ok = c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c is '_' or '-';
            if (!ok) { return false; }
        }

        return true;
    }
}
