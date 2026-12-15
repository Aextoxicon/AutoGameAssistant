using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Core.Runtime;

// 锚点文本匹配模式：Exact=现有子串匹配（确定性，默认），Fuzzy=字符级容错（OCR噪声/游戏更新措辞）
public enum AnchorMatchMode
{
    Exact,
    Fuzzy
}

// 模糊匹配参数，默认保守：短锚点回退子串，归一化编辑距离上限0.25
public sealed record AnchorMatchOptions(
    AnchorMatchMode Mode = AnchorMatchMode.Exact,
    double MaxDistanceRatio = 0.25,
    int MinAnchorLength = 3);

// 行内滑动窗口找与锚点最接近的等长子串，归一化编辑距离不超上限即命中
// 保留"锚点可嵌在行内"的子串语义，同时容忍少量OCR误差（漏字/错字/插字）
public static class FuzzyTextMatcher
{
    public static bool Matches(string lineText, string anchorText, AnchorMatchOptions options)
    {
        string line = TextNormalizer.Match(lineText);
        string target = TextNormalizer.Match(anchorText);
        if (target.Length == 0 || line.Length == 0) { return false; }

        // 短锚点模糊误报率高，回退确定性子串
        if (target.Length < options.MinAnchorLength)
        {
            return line.Contains(target, StringComparison.Ordinal);
        }

        if (line.Length < target.Length) { return false; }

        int best = int.MaxValue;
        for (int start = 0; start + target.Length <= line.Length; start++)
        {
            string window = line.Substring(start, target.Length);
            int distance = TextNormalizer.Levenshtein(window, target);
            if (distance < best)
            {
                best = distance;
                if (best == 0) { return true; }
            }
        }

        // 允许的错位数按目标长度比例缩放，OCR误差比例越低越稳
        return (double)best / target.Length <= options.MaxDistanceRatio;
    }
}
