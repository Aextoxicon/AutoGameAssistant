using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Handlers;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 文本回放：同一trace必须得出同一决策
public static class TextReplay
{
    public static bool Verify(
        GameConfig config,
        IReadOnlyList<TraceEvent> events,
        IReadOnlyList<ActionIntent> actions)
    {
        int decided = 0;
        int notSent = 0;
        foreach (TraceEvent traceEvent in events)
        {
            // 过渡拍、健康拍与断言挂起拍本来就不决策，重算不出可比的东西
            if (traceEvent.Kind is EventKind.Health or EventKind.Assert || traceEvent.Reason == "settle")
            {
                continue;
            }

            Decision? decision = Evaluate.Decide(
                config, FrameFrom(traceEvent), traceEvent.LoopId, 0, ElementsFrom(traceEvent));

            string expected = decision?.Action?.Verb ?? "";
            if (!expected.Equals(traceEvent.Action, StringComparison.Ordinal))
            {
                return false;
            }

            if (expected.Length == 0)
            {
                continue;
            }

            decided++;
            if (!traceEvent.Sent)
            {
                notSent++;
            }
        }

        // 决策只可能落到动作记录或漏发，前者数出来的动作数必须等于记录数
        return decided == actions.Count + notSent;
    }

    private static List<Observation> FrameFrom(TraceEvent traceEvent) =>
        [.. traceEvent.Signals.Select(x => new Observation(x.SignalId, x.Value, x.Tri, x.RoiId))];

    // 点击类动作要框中心，老trace没存Box就重建不出来，回放只能覆盖到非点击分支
    private static List<ObservedElement> ElementsFrom(TraceEvent traceEvent)
    {
        List<ObservedElement> elements = [];
        foreach (TracedSignal signal in traceEvent.Signals)
        {
            if (signal.Box is not { Length: 4 })
            {
                continue;
            }

            elements.Add(new ObservedElement(
                signal.SignalId, SemanticKind.Text, signal.Value,
                new ElementBox(signal.Box[0], signal.Box[1], signal.Box[2], signal.Box[3]),
                signal.RoiId, "", signal.Tri, "trace"));
        }

        return elements;
    }
}
