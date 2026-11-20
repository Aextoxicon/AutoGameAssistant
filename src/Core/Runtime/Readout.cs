using System.Globalization;
using System.Text.RegularExpressions;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Runtime;

public static partial class Readout
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;

    // 逗号按千分位剥掉，避免77,759被拆开
    public static double? Parse(string text, ReadoutDef def)
    {
        if (string.IsNullOrWhiteSpace(text)) { return null; }

        Match match;
        try
        {
            if (string.IsNullOrEmpty(def.Pattern))
            {
                match = DefaultPattern().Match(text);
            }
            else
            {
                match = Regex.Match(text, def.Pattern, Options);
            }
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (!match.Success) { return null; }
        string raw = match.Value.Replace(",", "", StringComparison.Ordinal);
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            return null;
        }

        return value * def.Scale;
    }

    // 静态正则，避免每帧重新解释模式
    [GeneratedRegex(@"[-+]?\d[\d,]*(?:\.\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex DefaultPattern();

    // 多数表决用于压制OCR抖动
    public static double? Vote(IReadOnlyList<string> samples, ReadoutDef def)
    {
        Dictionary<double, int> counts = [];
        foreach (string sample in samples)
        {
            if (Parse(sample, def) is not { } value) { continue; }
            counts[value] = counts.GetValueOrDefault(value) + 1;
        }

        if (counts.Count == 0) { return null; }

        double best = 0;
        int bestCount = 0;
        foreach ((double value, int count) in counts)
        {
            // 并列时取较小的值，免得抖上去的数被当成读数
            if (count > bestCount || (count == bestCount && value < best))
            {
                best = value;
                bestCount = count;
            }
        }

        return best;
    }

    public static IReadOnlyList<ObservedElement> Bind(
        IReadOnlyList<ObservedElement> elements, GameConfig config)
    {
        List<ObservedElement> result = [];
        foreach (ObservedElement element in elements)
        {
            SemanticElement? def = config.SemanticTable
                .FirstOrDefault(x => x.Id.Equals(element.Id, StringComparison.Ordinal));
            if (def?.Readout is null)
            {
                result.Add(element);
                continue;
            }

            double? value = Parse(element.Text, def.Readout);
            result.Add(element with { Value = value });
        }

        return result;
    }
}
