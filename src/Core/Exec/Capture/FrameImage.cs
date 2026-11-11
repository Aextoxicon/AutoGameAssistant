namespace AutoGameAssistant.Core.Exec.Capture;

// 帧落盘为32位BMP，用于标定颜色阈值与制作图标模板
public static class FrameImage
{
    // 只认自己写出的32位BMP，其它位深直接拒绝
    public static RoiFrame LoadBmp(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 54 || bytes[0] != 'B' || bytes[1] != 'M')
        {
            throw new InvalidDataException($"不是BMP文件: {path}");
        }

        int offset = BitConverter.ToInt32(bytes, 10);
        int width = BitConverter.ToInt32(bytes, 18);
        int height = BitConverter.ToInt32(bytes, 22);
        short bits = BitConverter.ToInt16(bytes, 28);

        if (bits != 32)
        {
            throw new NotSupportedException($"只支持32位BMP，实际{bits}位: {path}");
        }

        int absHeight = Math.Abs(height);
        int rowBytes = width * 4;
        if (width <= 0 || absHeight <= 0 || offset + (long)rowBytes * absHeight > bytes.Length)
        {
            throw new InvalidDataException($"BMP尺寸与数据长度不符: {path}");
        }

        byte[] bgra = new byte[rowBytes * absHeight];
        // 正高度是底部优先，负高度才是自上而下
        bool bottomUp = height > 0;
        for (int y = 0; y < absHeight; y++)
        {
            int srcRow = bottomUp ? absHeight - 1 - y : y;
            Array.Copy(bytes, offset + srcRow * rowBytes, bgra, y * rowBytes, rowBytes);
        }

        return new RoiFrame("snapshot", 0, bgra, width, absHeight, rowBytes);
    }

    public static void SaveBmp(string path, RoiFrame frame)
    {
        int width = frame.Width;
        int height = frame.Height;
        if (width <= 0 || height <= 0 || frame.Bgra.IsEmpty)
        {
            throw new ArgumentException("帧为空，无法写出图片", nameof(frame));
        }

        int rowBytes = width * 4;
        int imageSize = rowBytes * height;
        if (frame.Bgra.Length < (long)(height - 1) * frame.Stride + rowBytes)
        {
            throw new ArgumentException("帧数据短于声明的尺寸", nameof(frame));
        }

        string? parent = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        using FileStream stream = File.Create(path);
        using BinaryWriter writer = new(stream);

        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(54 + imageSize);
        writer.Write(0);
        writer.Write(54);

        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(0);
        writer.Write(imageSize);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);

        ReadOnlySpan<byte> pixels = frame.Bgra.Span;
        for (int y = height - 1; y >= 0; y--)
        {
            writer.Write(pixels.Slice(y * frame.Stride, rowBytes));
        }
    }
}
