using AutoGameAssistant.Core.Exec.Capture;

namespace AutoGameAssistant.Core.Exec.Ocr;

public enum OfflineReadError
{
    None,
    FileNotFound,
    FormatUnsupported,
    DecodeFailed,
    InvalidArgument,
    OcrUnavailable,
    OcrFailed
}

public sealed record OfflineReadLine(
    string Text, double Confidence, double X, double Y, double Width, double Height);

public sealed record OfflineReadResult(
    OfflineReadError Error,
    string Message,
    string Path,
    int Width,
    int Height,
    string? Engine,
    string? Lang,
    long ElapsedMs,
    IReadOnlyList<OfflineReadLine> Lines)
{
    public bool Success => Error == OfflineReadError.None;
}

// 离线帧OCR：同一张图与参数必得相同的文字/框/置信度，输出不含时间戳与随机量
public static class OfflineRead
{
    public static OfflineReadResult Read(string path, string? lang, string? roi, IOcrSource? ocr = null)
    {
        if (!TryParseRoi(roi, out int rx, out int ry, out int rw, out int rh, out string roiError))
        {
            return Fail(OfflineReadError.InvalidArgument, roiError, path);
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return Fail(OfflineReadError.FileNotFound, $"文件不存在: {path}", path);
        }

        // 只校验头部做错误归类，像素解码仍交给 FrameImage.LoadBmp
        OfflineReadError format = ProbeFormat(path);
        if (format != OfflineReadError.None)
        {
            string message = format switch
            {
                OfflineReadError.FileNotFound => $"无法读取文件: {path}",
                _ => $"只支持32位BMP: {path}"
            };
            return Fail(format, message, path);
        }

        RoiFrame frame;
        try
        {
            frame = FrameImage.LoadBmp(path);
        }
        catch (InvalidDataException e)
        {
            return Fail(OfflineReadError.DecodeFailed, e.Message, path);
        }
        catch (NotSupportedException e)
        {
            return Fail(OfflineReadError.FormatUnsupported, e.Message, path);
        }
        catch (IOException e)
        {
            return Fail(OfflineReadError.FileNotFound, e.Message, path);
        }

        ocr ??= new SimdOcrSource();
        if (!ocr.Available)
        {
            return Fail(
                OfflineReadError.OcrUnavailable, $"OCR 引擎不可用: {ocr.Id}",
                path, frame.Width, frame.Height);
        }

        long start = Environment.TickCount64;
        IReadOnlyList<OcrLine> lines;
        try
        {
            lines = ocr.Read(frame, new OcrReadSpec(lang, rx, ry, rw, rh));
        }
        catch (Exception e)
        {
            return Fail(
                OfflineReadError.OcrFailed, e.Message, path, frame.Width, frame.Height);
        }
        long elapsed = Environment.TickCount64 - start;

        List<OfflineReadLine> results = new(lines.Count);
        foreach (OcrLine line in lines)
        {
            OcrBox box = line.Box;
            results.Add(new OfflineReadLine(
                line.Text, line.Confidence, box.X, box.Y, box.Width, box.Height));
        }

        return new OfflineReadResult(
            OfflineReadError.None, "", path, frame.Width, frame.Height,
            ocr.Id, lang, elapsed, results);
    }

    private static OfflineReadResult Fail(
        OfflineReadError error, string message, string path,
        int width = 0, int height = 0) =>
        new(error, message, path, width, height, null, null, 0, []);

    private static OfflineReadError ProbeFormat(string path)
    {
        byte[] head = new byte[54];
        int read;
        try
        {
            using FileStream fs = File.OpenRead(path);
            read = fs.Read(head, 0, head.Length);
        }
        catch (IOException)
        {
            return OfflineReadError.FileNotFound;
        }

        if (read < 54 || head[0] != 'B' || head[1] != 'M')
        {
            return OfflineReadError.FormatUnsupported;
        }

        return BitConverter.ToInt16(head, 28) == 32
            ? OfflineReadError.None
            : OfflineReadError.FormatUnsupported;
    }

    private static bool TryParseRoi(
        string? roi, out int x, out int y, out int w, out int h, out string error)
    {
        x = y = w = h = 0;
        error = "";
        if (string.IsNullOrWhiteSpace(roi)) { return true; }

        string[] parts = roi.Split(',');
        if (parts.Length != 4
            || !int.TryParse(parts[0], out x)
            || !int.TryParse(parts[1], out y)
            || !int.TryParse(parts[2], out w)
            || !int.TryParse(parts[3], out h))
        {
            error = "--roi 需为 x,y,w,h 四个整数";
            return false;
        }

        return true;
    }
}
