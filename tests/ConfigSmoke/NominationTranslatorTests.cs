using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Ocr;
using Xunit;

namespace AutoGameAssistant.Tests;

public class NominationTranslatorTests
{
    private const int Width = 1920;
    private const int Height = 1080;

    [Fact]
    public void Translate_HitsAnchor_FillsPctAndElement()
    {
        NominationDraft draft = Draft(("select game", "SELECT GAME"));
        OcrLine line = Line("SELECT GAME", 384, 540, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Single(result.Plan.AddRois);
        Assert.Equal([0.2, 0.5, 0.1, 0.05], result.Plan.AddRois[0].Pct);
        Assert.Single(result.Plan.AddElements);
        Assert.Equal("select_game", result.Plan.AddElements[0].Id);
        Assert.Equal(ExperienceStatus.Hypothesis, result.Plan.AddElements[0].Status);
        Assert.Equal(ConfigOrigin.ModelGenerated, result.Plan.AddElements[0].Origin);
        Predicate when = Assert.IsType<Predicate>(result.Plan.AddElements[0].When);
        Assert.Equal(PredicateOp.OcrContains, when.Op);
        Assert.Equal("select_game_roi", when.Source);
        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public void Translate_MissedAnchor_NoFakeCoordinate()
    {
        NominationDraft draft = Draft(("unlock banner", "保证解锁"));

        NominationTranslation result = NominationTranslator.Translate(draft, [], Width, Height);

        Assert.Empty(result.Plan.AddRois);
        Assert.Empty(result.Plan.AddElements);
        Assert.Empty(result.Plan.AddLoops);
        Assert.Single(result.Unresolved);
        Assert.Equal("保证解锁", result.Unresolved[0].AnchorText);
    }

    [Fact]
    public void Translate_RepeatedAnchor_ReusesOneElement()
    {
        NominationDraft draft = Draft(
            ("select game mode", "SELECT MODE"),
            ("pick mode", "SELECT MODE"));
        OcrLine line = Line("SELECT MODE", 768, 540, 384, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Single(result.Plan.AddElements);
        Assert.Single(result.Plan.AddRois);
        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public void Translate_BuildsLoopWithForwardEvidence()
    {
        NominationDraft draft = Draft(
            ("select game", "SELECT GAME"),
            ("unlock banner", "RACE COMPLETE"));
        OcrLine[] lines =
        [
            Line("SELECT GAME", 384, 540, 192, 54),
            Line("RACE COMPLETE", 768, 100, 384, 54)
        ];

        NominationTranslation result = NominationTranslator.Translate(draft, lines, Width, Height);

        LoopDef loop = Assert.Single(result.Plan.AddLoops);
        Assert.Equal("nomination", loop.Id);
        Assert.Equal(PredicateOp.SignalPresent, loop.Until.Op);
        Assert.Equal("unlock_banner", loop.Until.Source);
        Assert.Equal(2, loop.Branches.Count);
        Assert.Equal("select_game", loop.Branches[0].When);
        Assert.Equal("confirm", loop.Branches[0].Do);
        Assert.Equal("select_game", loop.Branches[0].ClickTarget);
        Assert.Equal("else", loop.Branches[1].When);
        Assert.Equal("exit", loop.Branches[1].Next);
        Assert.Equal(ExperienceStatus.Hypothesis, loop.Status);
        Assert.Equal(["nomination"], result.Plan.Loops);
    }

    [Fact]
    public void Translate_EmptyAnchor_GoesUnresolved()
    {
        NominationDraft draft = Draft((" nameless", "   "));

        NominationTranslation result = NominationTranslator.Translate(draft, [], Width, Height);

        Assert.Empty(result.Plan.AddElements);
        Assert.Single(result.Unresolved);
    }

    [Fact]
    public void Translate_InvalidFrame_AllUnresolved()
    {
        NominationDraft draft = Draft(("select game", "SELECT GAME"));
        OcrLine line = Line("SELECT GAME", 384, 540, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], 0, 0);

        Assert.Empty(result.Plan.AddElements);
        Assert.Single(result.Unresolved);
    }

    private static NominationDraft Draft(params (string Name, string Anchor)[] steps)
    {
        List<NominationStep> list = [];
        for (int i = 0; i < steps.Length; i++)
        {
            list.Add(new NominationStep
            {
                Order = i + 1,
                Name = steps[i].Name,
                AnchorText = steps[i].Anchor,
                Confidence = NominationConfidence.High
            });
        }
        return new NominationDraft { GameId = "g", Steps = list };
    }

    private static OcrLine Line(string text, double x, double y, double w, double h) =>
        new("", text, 0.9, new OcrBox(text, x, y, w, h));
}
