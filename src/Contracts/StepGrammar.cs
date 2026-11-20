using System.Text;

namespace AutoGameAssistant.Contracts;

// verb取配置里的动作id，anchor枚举本帧可作锚点的屏幕文字，空串表示只按键不点
// 随请求下发，越界/造词在语法层就被拒绝，客户端校验只做兜底
public static class StepGrammar
{
    // 超长OCR行不适合做锚点（模型也难完整输出）
    public const int MaxAnchorLength = 32;

    public static string Build(IReadOnlyList<string> verbs, IReadOnlyList<string> lines)
    {
        // GBNF的引号是字面量分隔符，不属于输出内容，候选必须以转义形式包在字面量里
        string verbAlts = string.Join(" | ", verbs.Select(Literal));
        // 空串候选=只按键不点，始终在列
        string anchorAlts = string.Join(" | ", UsableLines(lines).Select(Literal).Prepend(Literal("")));
        return """
            # 单步动作约束：只输出一个动作
            # verb取配置里的动作id，anchor枚举本帧可锚屏幕文字，空串=只按键不点
            ws ::= [ \t\n]?
            verb ::= VERBS
            anchor ::= ANCHORS
            root ::= "{" ws "\"verb\":" ws verb ws "," ws "\"anchor\":" ws anchor ws "}"
            """.Replace("VERBS", verbAlts, StringComparison.Ordinal)
               .Replace("ANCHORS", anchorAlts, StringComparison.Ordinal);
    }

    // 非空，无控制字符，不超长，去重
    public static IReadOnlyList<string> UsableLines(IReadOnlyList<string> lines)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<string> result = [];
        foreach (string line in lines)
        {
            string t = line.Trim();
            if (t.Length == 0 || t.Length > MaxAnchorLength || ContainsControl(t)) { continue; }
            if (seen.Add(t)) { result.Add(t); }
        }
        return result;
    }

    // 转义引号包住内容，内容内的\与"再转义
    internal static string Literal(string value)
    {
        string inner = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return "\"\\\"" + inner + "\\\"\"";
    }

    private static bool ContainsControl(string s)
    {
        foreach (char c in s)
        {
            if (char.IsControl(c)) { return true; }
        }
        return false;
    }
}
