using System.Text;
using System.Text.Json;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;

namespace AutoGameAssistant.Core.Exec.Record;

// observe-only 录制：抓帧存盘 + 记录按键时间戳，纯旁观不发任何输入
public sealed class ObserveRecorder : IDisposable
{
    private readonly WgcCaptureBackend _capture;
    private readonly string _dir;
    private readonly string _framesDir;
    private bool _disposed;

    public ObserveRecorder(IntPtr hwnd, string dir)
    {
        _capture = new WgcCaptureBackend(hwnd);
        _dir = dir;
        _framesDir = Path.Combine(dir, "frames");
        Directory.CreateDirectory(_framesDir);
    }

    public bool Available => _capture.Available;

    // 返回存盘帧数；输入逐拍写 input.jsonl，帧按六位序号命名
    public int Run(int ticks, int intervalMs)
    {
        using var input = new StreamWriter(Path.Combine(_dir, "input.jsonl"), false, new UTF8Encoding(false));
        int saved = 0;
        long start = Environment.TickCount64;
        for (int tick = 0; tick < ticks; tick++)
        {
            RoiFrame frame = _capture.ReadRoi("screen", tick);
            if (frame.Bgra.Length > 0)
            {
                FrameImage.SaveBmp(Path.Combine(_framesDir, $"{tick:D6}.bmp"), frame);
                saved++;
            }

            long elapsed = Environment.TickCount64 - start;
            input.WriteLine(InputLine(tick, elapsed, KeyStateProbe.ReadPressed()));

            if (intervalMs > 0) { Thread.Sleep(intervalMs); }
        }

        File.WriteAllText(Path.Combine(_dir, "meta.json"), MetaLine(ticks, intervalMs, saved));
        return saved;
    }

    private static string InputLine(int tick, long tMs, IReadOnlyList<string> keys)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("tick", tick);
            w.WriteNumber("t_ms", tMs);
            w.WriteStartArray("keys");
            foreach (string key in keys) { w.WriteStringValue(key); }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string MetaLine(int ticks, int intervalMs, int saved)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("schema", 1);
            w.WriteString("created", DateTimeOffset.Now.ToString("O"));
            w.WriteNumber("ticks", ticks);
            w.WriteNumber("interval_ms", intervalMs);
            w.WriteNumber("frames_saved", saved);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public void Dispose()
    {
        if (_disposed) { return; }
        _capture.Dispose();
        _disposed = true;
    }
}
