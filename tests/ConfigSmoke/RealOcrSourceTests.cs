using System;
using System.Collections.Generic;
using System.Text;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Tests;

public class RealOcrSourceTests
{
    [Fact]
    public void Parse_WithChineseAndEscapes_ReturnsBoxes()
    {
        const string json = "{\"lines\":[{\"text\":\"开始游戏\",\"x\":100,\"y\":50,\"w\":80,\"h\":20},{\"text\":\"a\\\"b\",\"x\":0,\"y\":0,\"w\":10,\"h\":10}]}";

        IReadOnlyList<OcrBox> boxes = RealOcrSource.Parse(new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(json)));

        Assert.Equal(2, boxes.Count);
        Assert.Equal("开始游戏", boxes[0].Text);
        Assert.Equal(100, boxes[0].X);
        Assert.Equal(50, boxes[0].Y);
        Assert.Equal(80, boxes[0].Width);
        Assert.Equal(20, boxes[0].Height);
        Assert.Equal("a\"b", boxes[1].Text);
    }

    [Fact]
    public void Parse_WithNoLines_ReturnsEmpty()
    {
        IReadOnlyList<OcrBox> boxes = RealOcrSource.Parse(
            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes("{\"lines\":[]}")));

        Assert.Empty(boxes);
    }

    [Fact]
    public void ToLines_KeepsBoxAndRoiId()
    {
        OcrBox[] boxes = [new("开始游戏", 100, 50, 80, 20)];

        IReadOnlyList<OcrLine> lines = RealOcrSource.ToLines("main_menu", boxes);

        OcrLine line = Assert.Single(lines);
        Assert.Equal("main_menu", line.RoiId);
        Assert.Equal("开始游戏", line.Text);
        Assert.Equal(1.0, line.Confidence);
        Assert.Equal(new OcrBox("开始游戏", 100, 50, 80, 20), line.Box);
    }
}
