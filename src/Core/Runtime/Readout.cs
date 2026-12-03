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
