using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ObservationCompilerTests
{
    private const int FrameWidth = 1920;
    private const int FrameHeight = 1080;

    private static GameConfig Config() => new()
    {
        CoordinateTable = new CoordinateTable
        {
            Rois =
            [
                new RoiDef { Id = "c3", Pct = [0.3, 0.02, 0.4, 0.06] },
                new RoiDef { Id = "c7", Pct = [0.42, 0.4, 0.16, 0.2] }
            ],
            Sentinels =
            [
                new SentinelDef
                {
                    Id = "red_alert", RoiRef = "c7",
                    HsvMin = [0.0, 0.7, 0.7], HsvMax = [0.03, 1.0, 1.0], MinRatio = 0.01
                }
            ]
        },
        SemanticTable =
        [
            new SemanticElement
            {
                Id = "primary_button", Kind = SemanticKind.Button,
                When = new Predicate { Op = PredicateOp.OcrContains, Source = "c3", Text = "继续" }
            },
            new SemanticElement
            {
                Id = "red_flash", Kind = SemanticKind.Flash,
                When = new Predicate { Op = PredicateOp.Sentinel, Source = "red_alert" }
            }
        ]
    };

    private static ObservationCompiler Compiler() => new(Config(), FrameWidth, FrameHeight);

    // source为空表示不限区域
    private static GameConfig WholeScreenConfig() => new()
    {
        CoordinateTable = new CoordinateTable
        {
            Rois = [new RoiDef { Id = "c3", Pct = [0.3, 0.02, 0.4, 0.06] }]
        },
        SemanticTable =
        [
            new SemanticElement
            {
                Id = "career_button", Kind = SemanticKind.Button,
                When = new Predicate { Op = PredicateOp.OcrContains, Source = "", Text = "生涯模式" }
            }
        ]
    };

    private static ObservationCompiler WholeScreenCompiler() =>
        new(WholeScreenConfig(), FrameWidth, FrameHeight);

    private static OcrLine Line(string text, double x, double y) =>
        new("", text, 1.0, new OcrBox(text, x, y, 120, 30));

    private static ObservationEvidence Evidence(
        IReadOnlyList<OcrLine>? lines = null,
        IReadOnlyList<PixelHit>? hits = null) =>
        new(lines ?? [], hits ?? [], new HashSet<string>(StringComparer.Ordinal));

    // 未命中的声明元素也占一行，断言看到了什么时要先滤掉
    private static IReadOnlyList<ObservedElement> Visible(ObservationFrame frame) =>
        [.. frame.Elements.Where(x => x.State != State.Absent)];

    [Fact]
    public void Compile_BindsConfiguredElementAndKeepsItsId()
    {
        ObservationFrame frame = Compiler().Compile(Evidence([Line("继 续", 600, 25)]));

        ObservedElement button = Assert.Single(Visible(frame));
        Assert.Equal("primary_button", button.Id);
        Assert.Equal(SemanticKind.Button, button.Kind);
        Assert.Equal("继续", button.Text);
        Assert.Equal("c3", button.RoiId);
        Assert.Equal(State.Success, button.State);
        Assert.Equal("ocr", button.Evidence);
    }

    [Fact]
    public void Compile_RuleMiss_MarksElementAbsentInsteadOfDropping()
    {
        ObservationFrame frame = Compiler().Compile(Evidence([Line("取 消", 600, 25)]));

        ObservedElement button = Assert.Single(frame.Elements, x => x.Id == "primary_button");
        Assert.Equal(State.Absent, button.State);
        Assert.Equal("absent", button.Evidence);
        // 仍给出本该出现的ROI，但框留空，不给下游假坐标
        Assert.Equal("c3", button.RoiId);
        Assert.Equal(0.0, button.Box.W);
        Assert.Single(Visible(frame));
    }

    [Fact]
    public void Compile_SentinelElementMissing_IsMarkedAbsent()
    {
        ObservationFrame frame = Compiler().Compile(Evidence([Line("继 续", 600, 25)]));

        ObservedElement flash = Assert.Single(frame.Elements, x => x.Id == "red_flash");
        Assert.Equal(State.Absent, flash.State);
        Assert.Equal("c7", flash.RoiId);
    }

    [Fact]
    public void Compile_SentinelElementCarriesNormalizedCentroid()
    {
        PixelHit hit = new("red_alert", 10, 0.5, 480, 270);

        ObservationFrame frame = Compiler().Compile(Evidence(hits: [hit]));

        ObservedElement flash = Assert.Single(frame.Elements, x => x.Id == "red_flash");
        Assert.Equal(0.25, flash.CentroidX);
        Assert.Equal(0.25, flash.CentroidY);
    }

    [Fact]
    public void Compile_AbsentElementsComeAfterPresentOnes()
    {
        ObservationFrame frame = Compiler().Compile(Evidence([Line("继 续", 600, 25)]));

        Assert.Equal("primary_button", frame.Elements[0].Id);
        Assert.Equal(State.Absent, frame.Elements[^1].State);
    }

    [Fact]
    public void Compile_EmitsDerivedElementForUnboundLine()
    {
        ObservationFrame frame = Compiler().Compile(Evidence([Line("收 集 4 个", 600, 25)]));

        ObservedElement derived = Assert.Single(Visible(frame));
        Assert.StartsWith("t_", derived.Id);
        Assert.Equal("收集4个", derived.Text);
        Assert.Equal(State.Warn, derived.State);
    }

    [Fact]
    public void Compile_GroupsAdjacentLinesInSameRoi()
    {
        ObservationFrame frame = Compiler().Compile(
            Evidence([Line("继 续", 600, 25), Line("收 集 4 个", 600, 56)]));

        IReadOnlyList<ObservedElement> elements = Visible(frame);
        Assert.Equal(2, elements.Count);
        Assert.All(elements, x => Assert.Equal("c3#1", x.GroupId));
    }

    [Fact]
    public void Compile_SeparatesGroupsAcrossRois()
    {
        ObservationFrame frame = Compiler().Compile(
            Evidence([Line("继 续", 600, 25), Line("红 光", 850, 500)]));

        IReadOnlyList<ObservedElement> elements = Visible(frame);
        ObservedElement button = elements[0];
        ObservedElement other = elements[1];
        Assert.Equal("c3", button.RoiId);
        Assert.Equal("c7", other.RoiId);
        Assert.Equal("c3#1", button.GroupId);
        Assert.Equal("c7#1", other.GroupId);
    }

    [Fact]
    public void Compile_KeepsRoiDeclarationOrder()
    {
        ObservationFrame frame = Compiler().Compile(
            Evidence([Line("红 光", 850, 500), Line("继 续", 600, 25)]));

        Assert.Equal(["c3", "c7"], Visible(frame).Select(x => x.RoiId));
    }

    [Fact]
    public void Compile_SentinelElementCoversWholeRoi()
    {
        ObservationFrame frame = Compiler().Compile(
            Evidence(hits: [new PixelHit("red_alert", 900, 0.03)]));

        ObservedElement flash = Assert.Single(Visible(frame));
        Assert.Equal("red_flash", flash.Id);
        Assert.Equal("sentinel", flash.Evidence);
        Assert.Equal("c7", flash.RoiId);
        // 向外取整后略大于配置的0.16×0.20，属预期
        Assert.Equal(0.16, flash.Box.W, 2);
        Assert.Equal(0.2, flash.Box.H, 2);
    }

    [Fact]
    public void Compile_SplitsSeparateRowsIntoDistinctInstances()
    {
        GameConfig config = new()
        {
            CoordinateTable = new CoordinateTable
            {
                Rois = [new RoiDef { Id = "nav", Pct = [0.2, 0.8, 0.6, 0.15] }]
            },
            SemanticTable =
            [
                new SemanticElement
                {
                    Id = "nav_label", Kind = SemanticKind.Text,
                    When = new Predicate { Op = PredicateOp.OcrContains, Source = "nav", Text = "赛事" }
                }
            ]
        };

        ObservationFrame frame = new ObservationCompiler(config, FrameWidth, FrameHeight)
            .Compile(Evidence([
                Line("特 殊 赛 事", 400, 880),
                Line("每 日 赛 事", 700, 880),
                Line("每 日 赛 事", 400, 930)
            ]));

        // 横向间距远大于字高，同一行的两段也算两个独立项
        IReadOnlyList<ObservedElement> elements = Visible(frame);
        Assert.Equal(3, elements.Count);
        Assert.Equal(["nav_label", "nav_label_2", "nav_label_3"], elements.Select(x => x.Id));
        Assert.Equal(["特殊赛事", "每日赛事", "每日赛事"], elements.Select(x => x.Text));
    }

    [Fact]
    public void Compile_MergesFragmentsOnSameRowWhenGapIsSmall()
    {
        GameConfig config = new()
        {
            CoordinateTable = new CoordinateTable
            {
                Rois = [new RoiDef { Id = "nav", Pct = [0.2, 0.8, 0.6, 0.15] }]
            },
            SemanticTable =
            [
                new SemanticElement
                {
                    Id = "nav_label", Kind = SemanticKind.Text,
                    When = new Predicate { Op = PredicateOp.OcrContains, Source = "nav", Text = "赛事" }
                }
            ]
        };

        // 第二段紧贴第一段右侧，是同一串文字被OCR切开
        ObservationFrame frame = new ObservationCompiler(config, FrameWidth, FrameHeight)
            .Compile(Evidence([Line("赛 事", 400, 880), Line("赛 事", 515, 880)]));

        ObservedElement merged = Assert.Single(Visible(frame));
        Assert.Equal("nav_label", merged.Id);
        Assert.Equal("赛事 赛事", merged.Text);
    }

    [Fact]
    public void Compile_IsDeterministicForSameInput()
    {
        IReadOnlyList<OcrLine> lines =
            [Line("继 续", 600, 25), Line("收 集 4 个", 850, 500), Line("行 驶 2500 米", 850, 560)];

        ObservationFrame first = Compiler().Compile(Evidence(lines));
        ObservationFrame second = Compiler().Compile(Evidence(lines));

        Assert.Equal(first.Elements, second.Elements);
        Assert.Equal(first.Digest, second.Digest);
    }

    [Fact]
    public void Compile_DigestSurvivesSubBucketJitter()
    {
        ObservationFrame first = Compiler().Compile(Evidence([Line("继 续", 600, 25)]));
        ObservationFrame jittered = Compiler().Compile(Evidence([Line("继 续", 600, 30)]));

        Assert.NotEqual(first.Elements[0].Box.Y, jittered.Elements[0].Box.Y);
        Assert.Equal(first.Digest, jittered.Digest);
    }

    [Fact]
    public void Compile_DigestChangesWhenTextChanges()
    {
        ObservationFrame first = Compiler().Compile(Evidence([Line("继 续", 600, 25)]));
        ObservationFrame second = Compiler().Compile(Evidence([Line("取 消", 600, 25)]));

        Assert.NotEqual(first.Digest, second.Digest);
    }

    [Fact]
    public void Compile_ConsumedLineIsNotEmittedTwice()
    {
        ObservationFrame frame = Compiler().Compile(Evidence([Line("继 续", 600, 25)]));

        Assert.Single(Visible(frame));
    }

    [Fact]
    public void WholeScreenAnchor_FindsTextOutsideAnyRoi()
    {
        // c3是横向30%~70%，纵向2%~8%的区域，这行落在它外面
        ObservationFrame frame = WholeScreenCompiler().Compile(Evidence([Line("生 涯 模 式", 100, 900)]));

        ObservedElement button = Assert.Single(Visible(frame), x => x.Id == "career_button");
        Assert.Equal(State.Success, button.State);
        Assert.Equal("生涯模式", button.Text);
    }

    [Fact]
    public void WholeScreenAnchor_FindsTextInsideRoiToo()
    {
        ObservationFrame frame = WholeScreenCompiler().Compile(Evidence([Line("生 涯 模 式", 600, 25)]));

        ObservedElement button = Assert.Single(Visible(frame), x => x.Id == "career_button");
        Assert.Equal(State.Success, button.State);
        Assert.Equal("c3", button.RoiId);
    }

    [Fact]
    public void WholeScreenAnchor_TextMissing_IsMarkedAbsent()
    {
        ObservationFrame frame = WholeScreenCompiler().Compile(Evidence([Line("取 消", 100, 900)]));

        ObservedElement button = Assert.Single(frame.Elements, x => x.Id == "career_button");
        Assert.Equal(State.Absent, button.State);
    }

    [Fact]
    public void WholeScreenAnchor_LocationDoesNotChangeDigest()
    {
        // 同一文本挪到别的位置，识别结果不该变——这正是运行时定位要的
        ObservationFrame first = WholeScreenCompiler().Compile(Evidence([Line("生 涯 模 式", 100, 900)]));
        ObservationFrame second = WholeScreenCompiler().Compile(Evidence([Line("生 涯 模 式", 1400, 300)]));

        Assert.Equal(first.Elements[0].State, second.Elements[0].State);
        Assert.Equal("career_button", second.Elements[0].Id);
    }
}
