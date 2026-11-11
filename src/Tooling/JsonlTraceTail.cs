using System.Text.Json;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Tooling;

public sealed record TailResult(
    IReadOnlyList<TraceEvent> Events,
    int PartialLines,
    int InvalidLines);

public sealed class JsonlTraceTail
{
    private readonly string _path;

    public JsonlTraceTail(string path) => _path = path;

    public string Id => "trace_tail";

    public TailResult ReadAll()
    {
        List<TraceEvent> events = [];
        int partial = 0;
        int invalid = 0;
        if (!File.Exists(_path))
        {
            return new TailResult(events, partial, invalid);
        }

        string text = File.ReadAllText(_path);
        bool endsWithNewline = text.EndsWith('\n');
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            if (i == lines.Length - 1 && !endsWithNewline)
            {
                partial++;
                continue;
            }

            try
            {
                TraceEvent? traceEvent = AgaJson.ParseTrace(line);
                if (traceEvent is null)
                {
                    invalid++;
                    continue;
                }

                events.Add(traceEvent);
            }
            catch (JsonException)
            {
                invalid++;
            }
        }

        return new TailResult(events, partial, invalid);
    }
}
