using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Mcp;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ReadoutTests
{
    private static ReadoutDef Def(string? pattern = null, double scale = 1) => new()
    {
        Pattern = pattern ?? new ReadoutDef().Pattern,
        Scale = scale
    };

    [Theory]
    [InlineData("77 级 吕 7", 77)]
    [InlineData("227", 227)]
    [InlineData("3/8", 3)]
    [InlineData("77,759,104", 77759104)]
    [InlineData("1.71", 1.71)]
    public void Parse_TakesFirstNumber(string text, double expected)
    {
        Assert.Equal(expected, Readout.Parse(text, Def()));
    }

    [Fact]
    public void Parse_ReturnsNullWhenNoNumber()
    {
        Assert.Null(Readout.Parse("进 行 生 涯 模 式", Def()));
        Assert.Null(Readout.Parse("", Def()));
    }

    [Fact]
    public void Parse_AppliesScale()
    {
        Assert.Equal(2.27, Readout.Parse("227", Def(scale: 0.01))!.Value, 4);
    }

    [Fact]
    public void Parse_UsesCustomPattern()
    {
        Assert.Equal(42, Readout.Parse("00:42", Def(@"\d+(?=$)")));
    }

    [Fact]
    public void Bind_SetsValueOnReadoutElementsOnly()
    {
        GameConfig config = new()
        {
            SemanticTable =
            [
                new SemanticElement
                {
                    Id = "readout_speed",
                    When = new Predicate { Op = PredicateOp.OcrContains, Text = "227" },
                    Readout = Def()
                },
                new SemanticElement
                {
                    Id = "nav",
                    When = new Predicate { Op = PredicateOp.OcrContains, Text = "赛事" }
                }
            ]
        };
        List<ObservedElement> elements =
        [
            Element("readout_speed", "227"),
            Element("nav", "5")
        ];

        IReadOnlyList<ObservedElement> bound = Readout.Bind(elements, config);

        Assert.Equal(227, bound[0].Value);
        Assert.Null(bound[1].Value);
    }

    [Fact]
    public void Predicate_ComparesReadoutValue()
    {
        List<Observation> observations =
        [
            new("readout_speed", "227", State.Success, "hud"),
            new("readout_rank", "9", State.Success, "hud")
        ];
        // 默认判不超过，取反用于判更快
        Predicate slow = new()
        {
            Op = PredicateOp.SignalPresent,
            Source = "readout_speed",
            Value = 200
        };
        Predicate fast = new()
        {
            Op = PredicateOp.SignalPresent,
            Source = "readout_speed",
            Value = 200,
            Negate = true
        };
        Predicate first = new()
        {
            Op = PredicateOp.SignalPresent,
            Source = "readout_rank",
            Value = 3
        };

        Assert.Equal(State.Fail, ObservationPredicate.Evaluate(slow, observations));
        Assert.Equal(State.Success, ObservationPredicate.Evaluate(fast, observations));
        Assert.Equal(State.Fail, ObservationPredicate.Evaluate(first, observations));
    }

    [Fact]
    public void Predicate_ReadoutMissingIsWarn()
    {
        List<Observation> observations = [new("readout_speed", "227", State.Absent, "hud")];
        Predicate fast = new()
        {
            Op = PredicateOp.SignalPresent,
            Source = "readout_speed",
            Value = 200
        };

        Assert.Equal(State.Warn, ObservationPredicate.Evaluate(fast, observations));
    }

    private static ObservedElement Element(string id, string text) => new(
        id, SemanticKind.Readout, text, new ElementBox(0, 0, 0.1, 0.02), "hud", "hud#1", State.Success, "ocr");

    [Theory]
    [InlineData("38m", 38d)]
    [InlineData("638m", 638d)]
    [InlineData("▼638m", 638d)]
    public void Parse_DistanceText(string text, double expected)
    {
        Assert.Equal(expected, Readout.Parse(text, new ReadoutDef { Pattern = @"\d+(?=m)" }));
    }

    private sealed class FakeOcr(params string[] texts) : IOcrSource
    {
        public string Id => "fake";
        public bool Available => true;
        public IReadOnlyList<OcrLine> Read(RoiFrame frame, OcrReadSpec spec) =>
            texts.Select(t => new OcrLine("roi", t, 1, new OcrBox(t, 0, 0, 10, 10))).ToArray();
    }

    private static RoiFrame EmptyFrame()
    {
        byte[] buf = new byte[100 * 100 * 4];
        return new RoiFrame("test", 0, buf, 100, 100, 100 * 4);
    }

    [Fact]
    public void ReadDistance_TakesFirstNumberInCroppedRoi()
    {
        var ocr = new FakeOcr("▼", "638m", "12m");
        double? m = PageActionExecutor.ReadDistance(
            EmptyFrame(), ocr, [0.0, 0.0, 0.2, 0.2], new ReadoutDef { Pattern = @"\d+(?=m)" });
        // ▼无数字被跳过,取第一行可解析的638
        Assert.Equal(638, m);
    }

    [Fact]
    public void ReadDistance_NoNumber_ReturnsNull()
    {
        var ocr = new FakeOcr("▼", "前往梦游茶话会");
        double? m = PageActionExecutor.ReadDistance(
            EmptyFrame(), ocr, [0.0, 0.0, 0.2, 0.2], new ReadoutDef { Pattern = @"\d+(?=m)" });
        Assert.Null(m);
    }
}
