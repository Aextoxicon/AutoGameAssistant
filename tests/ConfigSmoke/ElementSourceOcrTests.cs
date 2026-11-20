using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ElementSourceOcrTests
{
    private const int FrameWidth = 1920;
    private const int FrameHeight = 1080;

    // 记录每次OCR读了哪块区域，用来验证采集范围
    private sealed class RecordingOcrSource : IOcrSource
    {
        public List<OcrReadSpec> Specs { get; } = [];

        // 整帧与ROI各回不同行，用来构造"同一文本被两路各切一次"的场景
        public IReadOnlyList<OcrLine> WholeLines { get; init; } = [];

        public IReadOnlyList<OcrLine> RoiLines { get; init; } = [];

        public string Id => "recording";

        public bool Available => true;

        public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec)
        {
            Specs.Add(spec);
            if (!spec.HasRoi)
            {
                return WholeLines.Count > 0
                    ? WholeLines
                    : [new OcrLine("", "整 帧 行", 1.0, new OcrBox("整 帧 行", 100, 900, 120, 30))];
            }

            return RoiLines.Count > 0
                ? RoiLines
                : [new OcrLine(frame.RoiId, "区 域 行", 1.0, new OcrBox("区 域 行", 600, 25, 120, 30))];
        }
    }

    private static GameConfig Config(bool wholeScreenAnchor)
    {
        GameConfig config = new()
        {
            CoordinateTable = new CoordinateTable
            {
                Rois = [new RoiDef { Id = "c3", Pct = [0.3, 0.02, 0.4, 0.06] }]
            }
        };

        if (wholeScreenAnchor)
        {
            config.SemanticTable =
            [
                new SemanticElement
                {
                    Id = "career_button", Kind = SemanticKind.Button,
                    When = new Predicate { Op = PredicateOp.OcrContains, Source = "", Text = "生涯模式" }
                }
            ];
        }

        return config;
    }

    private static RoiFrame Frame() => new(
        "screen", 0, new byte[FrameWidth * FrameHeight * 4], FrameWidth, FrameHeight, FrameWidth * 4);

    [Fact]
    public void NoWholeScreenAnchor_OnlyReadsDeclaredRois()
    {
        RecordingOcrSource ocr = new();

        IReadOnlyList<OcrLine> lines = ElementFrameSource.ReadRois(ocr, Frame(), Config(false), null);

        Assert.Single(ocr.Specs);
        Assert.True(ocr.Specs[0].HasRoi);
        Assert.Single(lines);
    }

    [Fact]
    public void WholeScreenAnchor_AddsWholeFrameRead()
    {
        RecordingOcrSource ocr = new();

        ElementFrameSource.ReadRois(ocr, Frame(), Config(true), null);

        Assert.Equal(2, ocr.Specs.Count);
        Assert.True(ocr.Specs[0].HasRoi);
        Assert.False(ocr.Specs[1].HasRoi);
    }

    [Fact]
    public void WholeScreenAnchor_KeepsLinesOutsideEveryRoi()
    {
        RecordingOcrSource ocr = new();

        IReadOnlyList<OcrLine> lines = ElementFrameSource.ReadRois(ocr, Frame(), Config(true), null);

        // 整帧那行落在ROI外，得留下
        Assert.Contains(lines, x => x.Text == "整 帧 行");
    }

    [Fact]
    public void WholeScreenAnchor_LinesInsideRoiComeFromRoiRead()
    {
        RecordingOcrSource ocr = new();

        IReadOnlyList<OcrLine> lines = ElementFrameSource.ReadRois(ocr, Frame(), Config(true), null);

        Assert.Contains(lines, x => x.RoiId == "c3");
    }

    [Fact]
    public void WholeScreenAnchor_SameTextStraddlingRoiEdge_KeptOnce()
    {
        // ROI右边界在x=1344，两行中心分居边界两侧但相距很近，属同一处文字被切两次
        RecordingOcrSource ocr = new()
        {
            RoiLines = [new OcrLine("c3", "确 定", 1.0, new OcrBox("确 定", 1300, 25, 80, 30))],
            WholeLines = [new OcrLine("", "确 定", 1.0, new OcrBox("确 定", 1310, 25, 80, 30))]
        };

        IReadOnlyList<OcrLine> lines = ElementFrameSource.ReadRois(ocr, Frame(), Config(true), null);

        Assert.Single(lines, x => x.Text == "确 定");
    }

    [Fact]
    public void WholeScreenAnchor_SameTextSideBySide_KeptBoth()
    {
        // 同一行左右两个"确定"，纵向相同但横向远隔，两份都得留
        RecordingOcrSource ocr = new()
        {
            RoiLines = [new OcrLine("c3", "确 定", 1.0, new OcrBox("确 定", 600, 25, 80, 30))],
            WholeLines = [new OcrLine("", "确 定", 1.0, new OcrBox("确 定", 1500, 25, 80, 30))]
        };

        IReadOnlyList<OcrLine> lines = ElementFrameSource.ReadRois(ocr, Frame(), Config(true), null);

        Assert.Equal(2, lines.Count(x => x.Text == "确 定"));
        Assert.Contains(lines, x => x.Box.X > 1400);
    }
}
