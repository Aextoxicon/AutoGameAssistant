using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutoGameAssistant.Core.Config;

// 全局技能资产:plan声明meta后按applies_when条件并入,game侧同名项优先
public static class GlobalSkillResolver
{
    private static readonly JsonDocumentOptions DocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string Resolve(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json, documentOptions: DocOptions); }
        catch (JsonException) { return json; }
        if (root is not JsonObject plan) { return json; }

        JsonObject? meta = plan["meta"] as JsonObject;
        HashSet<string> allow = StringSet(plan["skills"]);
        bool hasAllow = plan["skills"] is JsonArray;

        string dir = ResolveDir();
        if (Directory.Exists(dir))
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                JsonNode? node;
                try { node = JsonNode.Parse(File.ReadAllText(file), documentOptions: DocOptions); }
                catch (JsonException e) { throw new InvalidOperationException($"技能资产文件无效: {file}: {e.Message}"); }
                if (node is not JsonObject skill) { continue; }
                string id = StringOf(skill["id"]) ?? Path.GetFileNameWithoutExtension(file);
                if (hasAllow && !allow.Contains(id)) { continue; }
                if (skill["applies_when"] is not JsonObject when || !Matches(when, meta)) { continue; }
                if (skill["assets"] is JsonObject assets) { FillMissing(plan, assets); }
                if (skill["action_defaults"] is JsonObject defaults) { ApplyActionDefaults(plan, defaults); }
                if (Environment.GetEnvironmentVariable("AGA_SKILL_TRACE") == "1")
                {
                    Console.WriteLine($"SKILL applied {id} <- {Path.GetFileName(file)}");
                }
            }
        }

        plan.Remove("meta");
        plan.Remove("skills");
        return plan.ToJsonString();
    }

    private static bool Matches(JsonObject when, JsonObject? meta)
    {
        if (when.TryGetPropertyValue("genre", out JsonNode? g) && g is not null)
        {
            if (StringOf(g) != StringOf(meta?["genre"])) { return false; }
        }
        if (when["features"] is JsonArray features)
        {
            HashSet<string> have = StringSet(meta?["features"]);
            foreach (JsonNode? need in features)
            {
                if (StringOf(need) is { } s && !have.Contains(s)) { return false; }
            }
        }
        return true;
    }

    private static void FillMissing(JsonObject target, JsonObject source)
    {
        foreach ((string key, JsonNode? value) in source)
        {
            if (value is null) { continue; }
            if (!target.TryGetPropertyValue(key, out JsonNode? existing))
            {
                target[key] = value.DeepClone();
            }
            else if (existing is JsonObject eo && value is JsonObject so)
            {
                FillMissing(eo, so);
            }
        }
    }

    private static void ApplyActionDefaults(JsonObject plan, JsonObject defaults)
    {
        ApplyToSteps(plan["start_steps"], defaults);
        if (plan["loop"] is JsonObject loop)
        {
            ApplyToSteps(loop["steps"], defaults);
            ApplyToSteps(loop["advance_steps"], defaults);
        }
    }

    private static void ApplyToSteps(JsonNode? steps, JsonObject defaults)
    {
        if (steps is not JsonArray array) { return; }
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject step) { continue; }
            if (StringOf(step["action"]) is not { } action) { continue; }
            if (defaults[action] is JsonObject values) { FillMissing(step, values); }
        }
    }

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out string? s) ? s : null;

    private static HashSet<string> StringSet(JsonNode? node)
    {
        HashSet<string> set = new(StringComparer.Ordinal);
        if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                if (StringOf(item) is { } s) { set.Add(s); }
            }
        }
        return set;
    }

    private static string ResolveDir()
    {
        if (Environment.GetEnvironmentVariable("AGA_SKILLS_DIR") is { } env && env.Length > 0)
        {
            return env;
        }
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            DirectoryInfo? dir = new(start);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "config", "global_skills");
                if (Directory.Exists(candidate)) { return candidate; }
                dir = dir.Parent;
            }
        }
        return Path.Combine(Directory.GetCurrentDirectory(), "config", "global_skills");
    }
}
