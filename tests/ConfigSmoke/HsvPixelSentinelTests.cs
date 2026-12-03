using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Tests;

public class HsvPixelSentinelTests
{
    // h落在[0.95,1]或[0,0.05]
    private static readonly HsvRange Red = new(0.95, 0.05, 0.6, 1.0, 0.6, 1.0);

    [Fact]
    public void Detect_CountsPureRed()
    {
        PixelHit hit = Detect(Frame(4, 4, 0, 0, 255), PixelRect.Whole(4, 4));

        Assert.Equal(16, hit.Matches);
        Assert.Equal(1.0, hit.Ratio);
    }

    [Fact]
    public void Detect_MissesWhite()
    {
        PixelHit hit = Detect(Frame(4, 4, 255, 255, 255), PixelRect.Whole(4, 4));

        Assert.Equal(0, hit.Matches);
        Assert.Equal(0.0, hit.Ratio);
    }

    [Fact]
    public void Detect_IgnoresPixelsOutsideRoi()
    {
        RoiFrame frame = Frame(4, 4, (x, _) => x < 2 ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255));

        PixelHit hit = Detect(frame, new PixelRect(2, 0, 2, 4));

        Assert.Equal(0, hit.Matches);
    }

    [Fact]
    public void Detect_ReportsCentroidOfMatchedPixels()
    {
        RoiFrame frame = Frame(4, 4, (x, y) => x >= 2 && y >= 2 ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255));

        PixelHit hit = Detect(frame, PixelRect.Whole(4, 4));

        Assert.Equal(4, hit.Matches);
        Assert.Equal(2.5, hit.CentroidX);
        Assert.Equal(2.5, hit.CentroidY);
    }

    [Fact]
    public void Detect_CentroidIsFrameAbsoluteEvenWithRoiOffset()
    {
        RoiFrame frame = Frame(4, 4, (x, y) => x >= 2 && y >= 2 ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255));

        PixelHit hit = Detect(frame, new PixelRect(2, 2, 2, 2));

        Assert.Equal(2.5, hit.CentroidX);
        Assert.Equal(2.5, hit.CentroidY);
    }

    [Fact]
    public void Detect_CentroidZeroWhenNoMatch()
    {
        PixelHit hit = Detect(Frame(4, 4, 255, 255, 255), PixelRect.Whole(4, 4));

        Assert.Equal(0, hit.CentroidX);
        Assert.Equal(0, hit.CentroidY);
    }

    [Fact]
    public void Detect_ReportsRatioOverRoiArea()
    {
        RoiFrame frame = Frame(4, 4, (_, y) => y < 2 ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255));

        PixelHit hit = Detect(frame, PixelRect.Whole(4, 4));

        Assert.Equal(8, hit.Matches);
        Assert.Equal(0.5, hit.Ratio);
    }

    [Fact]
    public void Detect_WrapsHueAroundZero()
    {
        Assert.Equal(1, Detect(Frame(1, 1, 0, 0, 255), PixelRect.Whole(1, 1)).Matches);

        HsvRange green = new(0.4, 0.6, 0.6, 1.0, 0.6, 1.0);
        PixelHit missed = new HsvPixelSentinel().Detect(
            Frame(1, 1, 0, 0, 255), new PixelSpec("red_alert", PixelRect.Whole(1, 1), green));

        Assert.Equal(0, missed.Matches);
    }

    [Fact]
    public void Detect_ReturnsZeroOnEmptyFrame()
    {
        RoiFrame empty = new("screen", 0, ReadOnlyMemory<byte>.Empty, 0, 0, 0);

        Assert.Equal(0, Detect(empty, PixelRect.Whole(0, 0)).Matches);
    }

    [Fact]
    public void Detect_SkipsRowPadding()
    {
        // 每行2像素占8字节，实际跨度16字节，padding填成蓝色不应被算进任何一行
        byte[] bgra = new byte[2 * 16];
        for (int y = 0; y < 2; y++)
        {
            int row = y * 16;
            for (int x = 0; x < 2; x++)
            {
                int at = row + x * 4;
                bgra[at] = 0;
                bgra[at + 1] = 0;
                bgra[at + 2] = 255;
                bgra[at + 3] = 255;
            }

            for (int x = 8; x < 16; x += 4)
            {
                int at = row + x;
                bgra[at] = 255;
                bgra[at + 3] = 255;
            }
        }

        RoiFrame frame = new("screen", 0, bgra, 2, 2, 16);

        Assert.Equal(4, Detect(frame, PixelRect.Whole(2, 2)).Matches);
    }

    [Fact]
    public void Detect_ClipsRoiBeyondFrame()
    {
        PixelHit hit = Detect(Frame(4, 4, 0, 0, 255), new PixelRect(2, 2, 10, 10));

        Assert.Equal(4, hit.Matches);
        Assert.Equal(1.0, hit.Ratio);
    }

    private static PixelHit Detect(RoiFrame frame, PixelRect roi) =>
        new HsvPixelSentinel().Detect(frame, new PixelSpec("red_alert", roi, Red));

    private static RoiFrame Frame(int width, int height, byte b, byte g, byte r) =>
        Frame(width, height, (_, _) => (b, g, r));

    private static RoiFrame Frame(
        int width, int height, Func<int, int, (byte B, byte G, byte R)> color)
    {
        byte[] bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (byte b, byte g, byte r) = color(x, y);
                int at = (y * width + x) * 4;
                bgra[at] = b;
                bgra[at + 1] = g;
                bgra[at + 2] = r;
                bgra[at + 3] = 255;
            }
        }

        return new RoiFrame("screen", 0, bgra, width, height, width * 4);
    }
}
