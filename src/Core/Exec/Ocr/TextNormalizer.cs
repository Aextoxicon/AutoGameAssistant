using System.Text;

namespace AutoGameAssistant.Core.Exec.Ocr;

// Normalize给输出和阅读，Fold给匹配
public static class TextNormalizer
{
    // 全角数字字母转半角，并删掉中文两侧的空格，保持英文词间空格与中文标点原样
    public static string Normalize(string text)
    {
        if (string.IsNullOrEmpty(text)) { return ""; }

        string half = ToHalfWidth(text, punctuation: false);
        StringBuilder buffer = new(half.Length);
        for (int i = 0; i < half.Length; i++)
        {
            char c = half[i];
            if (c != ' ')
            {
                buffer.Append(c);
                continue;
            }

            char left = i > 0 ? half[i - 1] : '\0';
            char right = i + 1 < half.Length ? half[i + 1] : '\0';
            if (IsCjk(left) || IsCjk(right)) { continue; }
            if (buffer.Length == 0 || buffer[buffer.Length - 1] == ' ') { continue; }

            buffer.Append(' ');
        }

        return buffer.ToString().TrimEnd();
    }

    // 整行全为CJK或空白时删掉全部空白（OCR给中文排版加的空格），其余情况原样返回
    public static string CollapseCjkSpaces(string text)
    {
        if (string.IsNullOrEmpty(text)) { return ""; }

        bool allCjkOrWs = true;
        foreach (char c in text)
        {
            if (!IsCjk(c) && !char.IsWhiteSpace(c)) { allCjkOrWs = false; break; }
        }

        if (!allCjkOrWs) { return text; }

        StringBuilder buffer = new(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c)) { buffer.Append(c); }
        }

        return buffer.ToString();
    }

    // 去全部空白，全角转半角，英文转小写，标点与空格差异一并抹平
    public static string Fold(string text)
    {
        if (string.IsNullOrEmpty(text)) { return ""; }

        StringBuilder buffer = new(text.Length);
        foreach (char raw in text)
        {
            char c = ToHalfWidth(raw, punctuation: true);
            if (char.IsWhiteSpace(c)) { continue; }
            buffer.Append(c switch { '\u3002' => '.', '\u3001' => ',', _ => char.ToLowerInvariant(c) });
        }

        return buffer.ToString();
    }

    // 两侧走同一套规则，IR里的文本与OCR读出的文本才对得上
    // 先按纯CJK行规则删空格再Fold，中英文混排的行由Fold统一去空白
    public static string Match(string text) => Fold(CollapseCjkSpaces(text));

    private static string ToHalfWidth(string text, bool punctuation)
    {
        StringBuilder buffer = new(text.Length);
        foreach (char c in text) { buffer.Append(ToHalfWidth(c, punctuation)); }
        return buffer.ToString();
    }

    // 编辑距离，锚点模糊匹配用
    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) { return b.Length; }
        if (b.Length == 0) { return a.Length; }
        int[] prev = new int[b.Length + 1];
        int[] curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) { prev[j] = j; }
        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(prev[j] + 1, curr[j - 1] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }

    private static char ToHalfWidth(char c, bool punctuation) => c switch
    {
        '\u3000' => ' ',
        >= '\uFF10' and <= '\uFF19' => (char)(c - 0xFEE0),
        >= '\uFF21' and <= '\uFF3A' => (char)(c - 0xFEE0),
        >= '\uFF41' and <= '\uFF5A' => (char)(c - 0xFEE0),
        >= '\uFF01' and <= '\uFF5E' when punctuation => (char)(c - 0xFEE0),
        _ => c
    };

    private static bool IsCjk(char c) =>
        c is (>= '\u3000' and <= '\u303F')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uFF00' and <= '\uFFEF');
}
