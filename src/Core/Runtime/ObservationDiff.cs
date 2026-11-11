using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Runtime;

// 两帧之间的变化：元素集合固定，所以只报身份上发生了什么，不报新增删除
public sealed record ObservationDelta(
    IReadOnlyList<string> Appeared,
    IReadOnlyList<string> Disappeared,
    IReadOnlyList<string> Moved,
    IReadOnlyList<string> TextChanged)
{
    public static ObservationDelta Empty => new([], [], [], []);

    public bool IsEmpty =>
        Appeared.Count == 0 && Disappeared.Count == 0
        && Moved.Count == 0 && TextChanged.Count == 0;
}

public static class ObservationDiff
{
    public static ObservationDelta Compare(
        IReadOnlyList<ObservedElement> previous,
        IReadOnlyList<ObservedElement> current)
    {
        Dictionary<string, ObservedElement> before = Index(previous);
        Dictionary<string, ObservedElement> after = Index(current);

        List<string> appeared = [];
        List<string> disappeared = [];
        List<string> moved = [];
        List<string> textChanged = [];

        foreach ((string id, ObservedElement now) in after)
        {
            if (!before.ContainsKey(id))
            {
                appeared.Add(id);
                continue;
            }

            ObservedElement was = before[id];
            bool wasVisible = was.State != State.Absent;
            bool isVisible = now.State != State.Absent;

            if (!wasVisible && isVisible)
            {
                appeared.Add(id);
                continue;
            }

            if (wasVisible && !isVisible)
            {
                disappeared.Add(id);
                continue;
            }

            if (!isVisible) { continue; }

            if (!was.Text.Equals(now.Text, StringComparison.Ordinal)) { textChanged.Add(id); }

            if (was.Box.BucketX != now.Box.BucketX || was.Box.BucketY != now.Box.BucketY)
            {
                moved.Add(id);
            }
        }

        foreach (string id in before.Keys)
        {
            if (!after.ContainsKey(id)) { disappeared.Add(id); }
        }

        return new ObservationDelta(appeared, disappeared, moved, textChanged);
    }

    // 派生id由内容决定，同id即同一元素，多实例靠id后缀区分
    private static Dictionary<string, ObservedElement> Index(IReadOnlyList<ObservedElement> elements)
    {
        Dictionary<string, ObservedElement> map = new(StringComparer.Ordinal);
        foreach (ObservedElement element in elements)
        {
            map[element.Id] = element;
        }

        return map;
    }
}
