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
    public void Factory_ConfiguredSimdUsesSimd()
    {
        GameConfig config = new();
        config.CoordinateTable.Ocr.Engine = "simd";

        Assert.IsType<SimdOcrSource>(OcrSourceFactory.Create(config));
    }

    [Fact]
    public void Validator_RejectsWinOcrEngine()
    {
        GameConfig config = new();
        config.CoordinateTable.Ocr.Engine = "winocr";

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("ocr.engine"));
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

    [Fact]
    public void OcrDef_DefaultEngineIsSimd()
    {
        Assert.Equal("simd", new OcrDef().Engine);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zh-Hans")]
    [InlineData("ZH-cn")]
    public void SimdOcr_AcceptsChineseAndEmptyLang(string? lang)
    {
        Assert.True(SimdOcrSource.SupportsLang(lang));
    }

    [Fact]
    public void SimdOcr_RejectsNonChineseLang()
    {
        Assert.False(SimdOcrSource.SupportsLang("en-US"));
        RoiFrame frame = new("screen", 0, ReadOnlyMemory<byte>.Empty, 0, 0, 0);

        Assert.Throws<ArgumentException>(() =>
            new SimdOcrSource().Read(frame, new OcrReadSpec("en-US", 0, 0, 0, 0)));
    }

    [Fact]
    public void SimdOcr_Crop_UsesRoiOffsetAndStride()
    {
        const int FrameW = 4;
        const int FrameH = 3;
        const int Stride = 6 * 4;
        byte[] pixels = new byte[Stride * FrameH];
        for (int y = 0; y < FrameH; y++)
        {
            for (int x = 0; x < FrameW; x++)
            {
                int at = y * Stride + x * 4;
                pixels[at] = (byte)x;
                pixels[at + 1] = (byte)y;
            }
        }

        RoiFrame frame = new("screen", 0, pixels, FrameW, FrameH, Stride);
        byte[] crop = SimdOcrSource.Crop(frame, new OcrReadSpec(null, 2, 1, 2, 2),
            out int width, out int height, out int offsetX, out int offsetY);

        Assert.Equal(2, width);
        Assert.Equal(2, height);
        Assert.Equal(2, offsetX);
        Assert.Equal(1, offsetY);
        Assert.Equal(16, crop.Length);
        Assert.Equal((byte)2, crop[0]);
        Assert.Equal((byte)1, crop[1]);
        Assert.Equal((byte)2, crop[8]);
        Assert.Equal((byte)2, crop[9]);
    }

    [Fact]
    public void SimdOcr_Crop_ClampsRoiToFrame()
    {
        byte[] pixels = new byte[3 * 4 * 2];
        RoiFrame frame = new("screen", 0, pixels, 3, 2, 3 * 4);

        byte[] crop = SimdOcrSource.Crop(frame, new OcrReadSpec(null, 2, 1, 10, 10),
            out int width, out int height, out int offsetX, out int offsetY);

        Assert.Equal(1, width);
        Assert.Equal(1, height);
        Assert.Equal(2, offsetX);
        Assert.Equal(1, offsetY);
        Assert.Equal(4, crop.Length);
    }

    [Fact]
    public void SimdOcr_OffsetBox_TranslatesAndKeepsSize()
    {
        (float x, float y, float width, float height) =
            SimdOcrSource.OffsetBox(10, 20, 50, 40, 7, 9);

        Assert.Equal(17, x);
        Assert.Equal(29, y);
        Assert.Equal(40, width);
        Assert.Equal(20, height);
    }
}
