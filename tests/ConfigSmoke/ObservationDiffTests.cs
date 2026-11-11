using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ObservationDiffTests
{
    private static ObservedElement Element(
        string id, State state = State.Success, string text = "",
        double x = 0.1, double y = 0.2, string group = "") =>
        new(id, SemanticKind.Text, text, new ElementBox(x, y, 0.1, 0.05), "roi", group, state, "ocr");

    [Fact]
    public void Compare_IdenticalFrames_HasNoChanges()
    {
        IReadOnlyList<ObservedElement> frame = [Element("a"), Element("b")];

        ObservationDelta delta = ObservationDiff.Compare(frame, frame);

        Assert.True(delta.IsEmpty);
    }

    [Fact]
    public void Compare_AbsentBecomesVisible_ReportsAppeared()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a", State.Absent), Element("b")],
            [Element("a"), Element("b")]);

        Assert.Equal(["a"], delta.Appeared);
        Assert.Empty(delta.Disappeared);
    }

    [Fact]
    public void Compare_VisibleBecomesAbsent_ReportsDisappeared()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a"), Element("b")],
            [Element("a", State.Absent), Element("b")]);

        Assert.Equal(["a"], delta.Disappeared);
        Assert.Empty(delta.Appeared);
    }

    [Fact]
    public void Compare_IdVanishes_ReportsDisappeared()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a"), Element("b")],
            [Element("a")]);

        Assert.Equal(["b"], delta.Disappeared);
    }

    [Fact]
    public void Compare_BothAbsent_ReportsNothing()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a", State.Absent)],
            [Element("a", State.Absent)]);

        Assert.True(delta.IsEmpty);
    }

    [Fact]
    public void Compare_SubBucketOffset_IsNotMovement()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a", x: 0.100, y: 0.200)],
            [Element("a", x: 0.104, y: 0.203)]);

        Assert.Empty(delta.Moved);
    }

    [Fact]
    public void Compare_CrossBucketOffset_ReportsMoved()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a", x: 0.10)],
            [Element("a", x: 0.30)]);

        Assert.Equal(["a"], delta.Moved);
    }

    [Fact]
    public void Compare_TextChange_ReportsTextChanged()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a", text: "收集4个")],
            [Element("a", text: "收集7个")]);

        Assert.Equal(["a"], delta.TextChanged);
    }

    [Fact]
    public void Compare_StateFlip_DoesNotReportTextChange()
    {
        ObservationDelta delta = ObservationDiff.Compare(
            [Element("a", State.Absent)],
            [Element("a", State.Success, text: "继续")]);

        Assert.Equal(["a"], delta.Appeared);
        Assert.Empty(delta.TextChanged);
        Assert.Empty(delta.Moved);
    }
}
