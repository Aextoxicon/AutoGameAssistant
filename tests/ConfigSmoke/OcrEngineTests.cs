using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Tests;

public class OcrEngineTests
{
    [Fact]
    public void Factory_DefaultUsesSimd()
    {
        Assert.IsType<SimdOcrSource>(OcrSourceFactory.Create());
    }

    [Fact]
    public void Factory_WinOcrConfigUsesWinOcr()
    {
        GameConfig config = new();
        config.CoordinateTable.Ocr.Engine = "winocr";

        Assert.IsType<RealOcrSource>(OcrSourceFactory.Create(config));
    }

    [Fact]
    public void Validator_RejectsUnknownEngine()
    {
        GameConfig config = new();
        config.CoordinateTable.Ocr.Engine = "unknown";

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("ocr.engine"));
    }

    [Fact]
    public void SimdOcr_AvailableLoadsModel()
    {
        Assert.True(new SimdOcrSource().Available);
    }

    [Fact]
    public void SimdOcr_EmptyFrameReturnsEmpty()
    {
        RoiFrame frame = new("screen", 0, ReadOnlyMemory<byte>.Empty, 0, 0, 0);

        Assert.Empty(new SimdOcrSource().Read(frame, OcrReadSpec.Whole));
    }
}
