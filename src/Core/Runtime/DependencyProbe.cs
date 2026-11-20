using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Embedding;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// DeclaredStatus来自清单，ProbeKind说明本次调用用的是真实现还是桩，两者不互相覆盖
public readonly record struct DependencyCall(
    string Id, string DeclaredStatus, string ProbeKind, bool Available, string Effect);

public static class DependencyProbe
{
    public static IReadOnlyList<DependencyCall> Runtime()
    {
        ICaptureBackend capture = new StubCaptureBackend();
        IOcrSource ocr = new FakeOcrSource();
        IPixelSentinel pixel = new StubPixelSentinel();
        IEmbeddingIndex index = new StubEmbeddingIndex();
        var input = new RecordingActionSink();
        // 探针不真发键
        var live = new SendInputActionSink(IntPtr.Zero, new Dictionary<string, string>());
        ITraceSink trace = new NullTraceSink();

        IReadOnlyList<Observation> probed = new DetectorChain(capture, ocr, pixel, index).Probe(0);
        input.Emit(new ActionIntent("noop", 0));
        trace.Append(new TraceEvent { Tick = 0, Kind = EventKind.Tick });

        return
        [
            new DependencyCall(capture.Id, DeclaredStatus(capture.Id), "stub", capture.Available, probed[0].Value),
            new DependencyCall(ocr.Id, DeclaredStatus(ocr.Id), "stub", ocr.Available, probed[1].Value),
            new DependencyCall(index.Id, DeclaredStatus(index.Id), "stub", index.Available, probed[3].Value),
            new DependencyCall(pixel.Id, DeclaredStatus(pixel.Id), "stub", pixel.Available, probed[2].Value),
            new DependencyCall(input.Id, DeclaredStatus(input.Id), "real", input.Available, $"recorded={input.Recorded.Count}"),
            new DependencyCall(live.Id, DeclaredStatus(live.Id), "real", live.Available, "keyboard+mouse;need_foreground"),
            new DependencyCall("jsonl_trace", DeclaredStatus("jsonl_trace"), "stub", true, "null_sink")
        ];
    }

    private static string DeclaredStatus(string id) =>
        DependencyCatalog.Items.FirstOrDefault(x => x.Id == id)?.Status ?? "unknown";
}
