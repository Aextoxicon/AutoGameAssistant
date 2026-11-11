using System.Text;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Runtime;

public interface ITraceSink
{
    void Append(TraceEvent traceEvent);
}

public sealed class NullTraceSink : ITraceSink
{
    public void Append(TraceEvent traceEvent)
    {
    }
}

public sealed class JsonlTraceSink : ITraceSink, IDisposable
{
    private readonly StreamWriter _writer;

    public JsonlTraceSink(string path)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(path));
        if (parent is not null)
        {
            Directory.CreateDirectory(parent);
        }

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(stream, new UTF8Encoding(false));
    }

    public void Append(TraceEvent traceEvent) => _writer.WriteLine(AgaJson.SerializeTrace(traceEvent));

    public void Dispose()
    {
        _writer.Flush();
        _writer.Dispose();
    }
}
