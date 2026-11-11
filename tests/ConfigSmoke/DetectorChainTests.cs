using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Embedding;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class DetectorChainTests
{
    [Fact]
    public void Probe_WithStubs_ReturnsFourWarnObservations()
    {
        IReadOnlyList<Observation> probed = new DetectorChain().Probe(0);

        Assert.Equal(4, probed.Count);
        Assert.All(probed, x => Assert.Equal(State.Warn, x.Tri));
        Assert.Equal(
            ["wgc_capture", "win_media_ocr", "pixel_sentinel", "embedding_index"],
            probed.Select(x => x.SignalId));
    }

    [Fact]
    public void Probe_Calls_EachDetector_Once_WithSameTick()
    {
        var detectors = new ReadyDetectors();
        IReadOnlyList<Observation> probed =
            new DetectorChain(detectors, detectors, detectors, detectors).Probe(7);

        Assert.Equal(1, detectors.CaptureCalls);
        Assert.Equal(1, detectors.OcrCalls);
        Assert.Equal(1, detectors.PixelCalls);
        Assert.Equal(1, detectors.EmbeddingCalls);
        Assert.Equal(7, detectors.LastTick);
        Assert.Equal(4, probed.Count);
        Assert.All(probed, x => Assert.Equal(State.Success, x.Tri));
    }

    [Fact]
    public void TickLoop_Calls_Detectors_EachTick_AndKeepsPrimarySignal()
    {
        var detectors = new ReadyDetectors();
        var actions = new RecordingActionSink();
        LoadResult load = Load();
        var context = new EpisodeContext
        {
            Config = load.Config!,
            Manifest = ConfigCompiler.Compile(load.Config!, load.ContentHash, ""),
            Detectors = new DetectorChain(detectors, detectors, detectors, detectors),
            Actions = actions
        };

        EpisodeResult result = new TickLoop().Run(context, 5);

        Assert.Equal(5, detectors.CaptureCalls);
        Assert.Equal(5, detectors.OcrCalls);
        Assert.Equal(5, detectors.PixelCalls);
        Assert.Equal(5, detectors.EmbeddingCalls);
        Assert.Equal(5, result.Events.Count);
        Assert.Equal(5, actions.Recorded.Count);
        Assert.All(result.Events, x => Assert.Equal("distance", x.SignalId));
        Assert.All(result.Events, x => Assert.Equal(State.Success, x.Assert));
        Assert.True(TextReplay.Verify(load.Config!, result.Events, actions.Recorded));
    }

    private static LoadResult Load() => ConfigLoader.Load(FindConfig());

    private static string FindConfig()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", "game.example.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到 config/game.example.json");
    }

    private sealed class ReadyDetectors : ICaptureBackend, IOcrSource, IPixelSentinel, IEmbeddingIndex
    {
        public int CaptureCalls { get; private set; }
        public int OcrCalls { get; private set; }
        public int PixelCalls { get; private set; }
        public int EmbeddingCalls { get; private set; }
        public long LastTick { get; private set; }

        string ICaptureBackend.Id => "wgc_capture";
        string IOcrSource.Id => "win_media_ocr";
        string IPixelSentinel.Id => "pixel_sentinel";
        string IEmbeddingIndex.Id => "embedding_index";

        bool ICaptureBackend.Available => true;
        bool IOcrSource.Available => true;
        bool IPixelSentinel.Available => true;
        bool IEmbeddingIndex.Available => true;

        public RoiFrame ReadRoi(string roiId, long tick)
        {
            CaptureCalls++;
            LastTick = tick;
            return new RoiFrame(roiId, tick, ReadOnlyMemory<byte>.Empty, 0, 0, 0);
        }

        public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec)
        {
            OcrCalls++;
            LastTick = frame.Tick;
            return [new OcrLine(frame.RoiId, "40", 1.0, new OcrBox("40", 0, 0, 0, 0))];
        }

        public PixelHit Detect(RoiFrame frame, PixelSpec spec)
        {
            PixelCalls++;
            LastTick = frame.Tick;
            return new PixelHit(spec.SignalId, 0, 0.0);
        }

        public NearestMatch? Match(RoiFrame frame)
        {
            EmbeddingCalls++;
            LastTick = frame.Tick;
            return null;
        }
    }
}
