using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Tests;

public class OfflineReadTests
{
    private const int Width = 64;
    private const int Height = 32;

    private static string WriteBmp()
    {
        string path = TempPath();
        byte[] bgra = new byte[Width * Height * 4];
        FrameImage.SaveBmp(
            path, new RoiFrame("test", 0, bgra, Width, Height, Width * 4));
        return path;
    }

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"aga-readfile-{Guid.NewGuid():N}.bmp");

    [Fact]
    public void Read_ReturnsImageSizeAndBoxCoordinatesInImageSpace()
    {
        string path = WriteBmp();
        try
        {
            OcrBox box = new("测试", 10, 5, 20, 8);
            var ocr = new FixedOcr(new OcrLine("test", "测试", 0.9, box));

            OfflineReadResult result = OfflineRead.Read(path, null, "4,6,20,10", ocr);

            Assert.True(result.Success);
            Assert.Equal(Width, result.Width);
            Assert.Equal(Height, result.Height);
            Assert.Equal("fixed_test", result.Engine);
            // ROI 参数原样传给 OCR，但返回的 box 仍是整帧像素坐标
            Assert.Equal(new OcrReadSpec(null, 4, 6, 20, 10), ocr.LastSpec);
            OfflineReadLine line = Assert.Single(result.Lines);
            Assert.Equal("测试", line.Text);
            Assert.Equal(0.9, line.Confidence, 4);
            Assert.Equal(box.X, line.X);
            Assert.Equal(box.Y, line.Y);
            Assert.Equal(box.Width, line.Width);
            Assert.Equal(box.Height, line.Height);
            Assert.True(line.X >= 0 && line.Y >= 0
                && line.X + line.Width <= Width && line.Y + line.Height <= Height);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_RepeatableForSameImage()
    {
        string path = WriteBmp();
        try
        {
            OcrBox box = new("重复", 3, 7, 12, 6);
            OfflineReadResult a = OfflineRead.Read(
                path, null, null, new FixedOcr(new OcrLine("test", "重复", 0.8, box)));
            OfflineReadResult b = OfflineRead.Read(
                path, null, null, new FixedOcr(new OcrLine("test", "重复", 0.8, box)));

            Assert.Equal(a.Width, b.Width);
            Assert.Equal(a.Height, b.Height);
            Assert.Equal(a.Lines, b.Lines);
            Assert.Equal(a.Engine, b.Engine);
            Assert.Equal(a.Lang, b.Lang);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_FileNotFound()
    {
        OfflineReadResult r = OfflineRead.Read(TempPath(), null, null, new FixedOcr());
        Assert.Equal(OfflineReadError.FileNotFound, r.Error);
    }

    [Fact]
    public void Read_FormatUnsupported()
    {
        string path = TempPath();
        try
        {
            File.WriteAllBytes(path, new byte[] { 0x01, 0x02, 0x03 });
            Assert.Equal(
                OfflineReadError.FormatUnsupported,
                OfflineRead.Read(path, null, null, new FixedOcr()).Error);

            File.WriteAllBytes(path, new byte[64]);
            Assert.Equal(
                OfflineReadError.FormatUnsupported,
                OfflineRead.Read(path, null, null, new FixedOcr()).Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_DecodeFailedWhenDataTruncated()
    {
        string path = TempPath();
        try
        {
            // 头部是合法32位BMP，但像素数据缺失，LoadBmp 抛 InvalidDataException
            WriteHeaderOnlyBmp(path);
            OfflineReadResult r = OfflineRead.Read(path, null, null, new FixedOcr());
            Assert.Equal(OfflineReadError.DecodeFailed, r.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_InvalidRoi()
    {
        string path = WriteBmp();
        try
        {
            OfflineReadResult r = OfflineRead.Read(path, null, "1,2,3", new FixedOcr());
            Assert.Equal(OfflineReadError.InvalidArgument, r.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_OcrUnavailable()
    {
        string path = WriteBmp();
        try
        {
            var ocr = new FixedOcr { Available = false };
            OfflineReadResult r = OfflineRead.Read(path, null, null, ocr);
            Assert.Equal(OfflineReadError.OcrUnavailable, r.Error);
            Assert.Equal(Width, r.Width);
            Assert.Equal(Height, r.Height);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_OcrFailed()
    {
        string path = WriteBmp();
        try
        {
            var ocr = new FixedOcr { Throw = true };
            OfflineReadResult r = OfflineRead.Read(path, null, null, ocr);
            Assert.Equal(OfflineReadError.OcrFailed, r.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WriteHeaderOnlyBmp(string path)
    {
        using FileStream fs = File.Create(path);
        using BinaryWriter w = new(fs);
        w.Write((byte)'B');
        w.Write((byte)'M');
        w.Write(54 + Width * Height * 4);
        w.Write(0);
        w.Write(54);
        w.Write(40);
        w.Write(Width);
        w.Write(Height);
        w.Write((short)1);
        w.Write((short)32);
        w.Write(0);
        w.Write(Width * Height * 4);
        w.Write(new byte[54 - 38]);
    }

    private sealed class FixedOcr(params OcrLine[] lines) : IOcrSource
    {
        public string Id => "fixed_test";
        public bool Available { get; init; } = true;
        public bool Throw { get; init; }
        public OcrReadSpec? LastSpec { get; private set; }

        public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec)
        {
            LastSpec = spec;
            if (Throw) { throw new InvalidOperationException("ocr failed"); }
            return lines;
        }
    }
}
