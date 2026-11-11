using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Tooling.Exec.Trace;

// trace渲染契约：把episode的trace事件呈现成可读视图
public interface ITraceView
{
    string Id { get; }
    int Render(IReadOnlyList<TraceEvent> events);
}

public sealed class CliTraceView : ITraceView
{
    public string Id => "dashboard";

    public int Render(IReadOnlyList<TraceEvent> events)
    {
        foreach (TraceEvent traceEvent in events)
        {
            Console.WriteLine(
                $"  t={traceEvent.Tick} loop={traceEvent.LoopId} signal={traceEvent.SignalId} " +
                $"value={traceEvent.Value} machine={traceEvent.MachineState} assert={traceEvent.Assert}");
        }

        return events.Count;
    }
}
