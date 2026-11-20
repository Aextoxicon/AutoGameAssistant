using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutoGameAssistant.Contracts;

// 网页模型常把断言写成空串或裸id，这里补成断言对象，缺观测源的交给校验去报
public static class PlanNormalizer
{
    public static string Normalize(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return json;
        }

        if (root is not JsonObject plan) { return json; }

        if (plan["add_loops"] is JsonArray loops)
        {
            foreach (JsonNode? node in loops)
            {
                if (node is JsonObject loop) { NormalizeLoop(loop); }
            }
        }

        return plan.ToJsonString();
    }

    private static void NormalizeLoop(JsonObject loop)
    {
        if (TryString(loop["until"], out string until))
        {
            if (until.Trim().Length == 0) { loop.Remove("until"); }
            else { loop["until"] = Predicate(until.Trim()); }
        }

        NormalizePredicateList(loop["guards"] as JsonArray);

        if (loop["branches"] is not JsonArray branches) { return; }
        foreach (JsonNode? node in branches)
        {
            if (node is not JsonObject branch) { continue; }
            if (TryString(branch["guard"], out string guard)) { branch["guard"] = Predicate(guard.Trim()); }
            NormalizePredicateList(branch["expect"] as JsonArray);
        }
    }

    private static void NormalizePredicateList(JsonArray? items)
    {
        if (items is null) { return; }
        for (int i = 0; i < items.Count; i++)
        {
            if (TryString(items[i], out string source)) { items[i] = Predicate(source.Trim()); }
        }
    }

    // 裸id按SignalPresent理解，这是模型最可能想表达的意思
    private static JsonObject Predicate(string source) => new()
    {
        ["op"] = "SignalPresent",
        ["source"] = source,
        ["text"] = "",
        ["negate"] = false
    };

    private static bool TryString(JsonNode? node, out string value)
    {
        value = "";
        if (node is JsonValue item && item.TryGetValue(out string? text) && text is not null)
        {
            value = text;
            return true;
        }

        return false;
    }
}
