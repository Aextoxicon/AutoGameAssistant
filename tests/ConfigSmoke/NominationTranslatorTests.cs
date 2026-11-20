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
        Assert.Equal(PredicateOp.SignalPresent, loop.Until!.Op);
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
    public void Translate_EmptyAnchor_BecomesElseAction()
    {
        NominationDraft draft = Draft((" scan", "   ", "move_right", ""));

        NominationTranslation result = NominationTranslator.Translate(draft, [], Width, Height);

        Assert.Empty(result.Plan.AddElements);
        Assert.Empty(result.Unresolved);
        LoopDef loop = Assert.Single(result.Plan.AddLoops);
        BranchDef action = Assert.Single(loop.Branches);
        Assert.Equal("else", action.When);
        Assert.Equal("move_right", action.Do);
        Assert.Equal("same_loop", action.Next);
        Assert.Equal("", action.ClickTarget);
    }

    [Fact]
    public void Translate_ActionThenAnchor_ScansUntilAnchor()
    {
        NominationDraft draft = Draft(
            (" scan", "", "move_right", ""),
            (" claim", "领取奖励", "confirm", ""));
        OcrLine line = Line("领取奖励", 384, 200, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Empty(result.Unresolved);
        LoopDef loop = Assert.Single(result.Plan.AddLoops);
        Assert.Equal(2, loop.Branches.Count);
        Assert.Equal("claim", loop.Branches[0].When);
        Assert.Equal("confirm", loop.Branches[0].Do);
        Assert.Equal("claim", loop.Branches[0].ClickTarget);
        Assert.Equal("else", loop.Branches[1].When);
        Assert.Equal("move_right", loop.Branches[1].Do);
        Assert.Equal("", loop.Branches[1].ClickTarget);
        Assert.Equal("same_loop", loop.Branches[1].Next);
        Assert.Equal(PredicateOp.SignalPresent, loop.Until!.Op);
        Assert.Equal("claim", loop.Until.Source);
    }

    [Fact]
    public void Translate_MultipleActions_KeepsFirstVerb()
    {
        NominationDraft draft = Draft(
            (" scan", "", "move_right", ""),
            (" back", "", "dodge", ""),
            (" claim", "领取奖励", "confirm", ""));
        OcrLine line = Line("领取奖励", 384, 200, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        LoopDef loop = Assert.Single(result.Plan.AddLoops);
        BranchDef action = Assert.Single(loop.Branches, x => x.When == "else");
        Assert.Equal("move_right", action.Do);
        Assert.Single(result.Plan.AddElements);
    }

    [Fact]
    public void Translate_ActionTail_AgreesWithAnchorGuard()
    {
        NominationDraft draft = Draft(
            (" claim", "领取奖励", "confirm", ""),
            (" rewind", "", "wheel_up", ""));
        OcrLine line = Line("领取奖励", 384, 200, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        LoopDef loop = Assert.Single(result.Plan.AddLoops);
        Assert.Equal("claim", loop.Branches[0].When);
        Assert.Equal("confirm", loop.Branches[0].Do);
        Assert.Equal("claim", loop.Branches[0].ClickTarget);
        Assert.Equal("else", loop.Branches[1].When);
        Assert.Equal("wheel_up", loop.Branches[1].Do);
        Assert.Equal("", loop.Branches[1].ClickTarget);
        Assert.Equal("same_loop", loop.Branches[1].Next);
        Assert.Equal(PredicateOp.SignalPresent, loop.Until!.Op);
        Assert.True(loop.Until.Negate);
        Assert.Equal("claim", loop.Until.Source);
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

    [Fact]
    public void Translate_SingleCharAnchor_GoesUnresolved()
    {
        NominationDraft draft = Draft(("zero", "0"));
        OcrLine line = Line("0 ， 0 系 列 赛 分 数", 384, 540, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Empty(result.Plan.AddElements);
        Assert.Single(result.Unresolved);
    }

    [Fact]
    public void Translate_PureDigitAnchor_GoesUnresolved()
    {
        NominationDraft draft = Draft(("score", "592"));
        OcrLine line = Line("008 ， 592", 384, 540, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Empty(result.Plan.AddElements);
        Assert.Single(result.Unresolved);
    }

    [Fact]
    public void Translate_DigitPlusLetterAnchor_StillHits()
    {
        NominationDraft draft = Draft(("level", "17级"));
        OcrLine line = Line("17 级 吕 7 旭", 384, 540, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Single(result.Plan.AddElements);
        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public void Translate_FuzzyAnchor_MatchesRewrittenOcr()
    {
        NominationDraft draft = Draft(("reward", "言取大奖吧"));
        OcrLine line = Line("赢 取 大 奖 吧 ！", 384, 540, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Single(result.Plan.AddElements);
        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public void Translate_UnrelatedAnchor_StaysUnresolved()
    {
        NominationDraft draft = Draft(("car", "选择中间那列上面的车"));
        OcrLine line = Line("排 行 榜", 384, 540, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        Assert.Empty(result.Plan.AddElements);
        Assert.Single(result.Unresolved);
    }

    [Fact]
    public void Translate_GoalMentionsScreenText_UsesOnlyThatLine()
    {
        NominationDraft draft = Draft(("whatever", "17级吕7旭"));
        draft.Goal = "去多人联赛，点击做好准备进入对局";
        OcrLine button = Line("做 好 准 备", 1610, 915, 117, 28);
        OcrLine noise = Line("17 级 吕 7 旭", 794, 14, 120, 22);

        NominationTranslation result = NominationTranslator.Translate(
            draft, [noise, button], Width, Height);

        SemanticElement element = Assert.Single(result.Plan.AddElements);
        Assert.Equal("做 好 准 备", element.Label);
        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public void Translate_GoalMatchesNothing_FallsBackToModelSteps()
    {
        NominationDraft draft = Draft(("level", "17级"));
        draft.Goal = "打开设置调整音量";
        OcrLine line = Line("17 级 吕 7 旭", 794, 14, 120, 22);

        NominationTranslation result = NominationTranslator.Translate(
            draft, [line], Width, Height);

        Assert.Single(result.Plan.AddElements);
    }

    [Fact]
    public void Translate_SingleAnchor_LoopClicksUntilGone()
    {
        NominationDraft draft = Draft(("only", "做好准备"));
        OcrLine line = Line("做 好 准 备", 1610, 915, 117, 28);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);

        LoopDef loop = Assert.Single(result.Plan.AddLoops);
        Assert.True(loop.Until!.Negate);
        Assert.Equal("only", loop.Until.Source);
        Assert.Equal("confirm", loop.Branches[0].Do);
        Assert.Equal("only", loop.Branches[0].ClickTarget);
        Assert.Equal("exit", loop.Branches[1].Next);
    }

    [Fact]
    public void Translate_VerbAndLoop_SplitsIntoChainedLoops()
    {
        NominationDraft draft = Draft(
            ("career", "进行生涯模式", "confirm", "enter"),
            ("banner", "RACE COMPLETE", "confirm", "enter"),
            ("claim", "领取奖励", "dodge", "claim"));
        OcrLine[] lines =
        [
            Line("进行生涯模式", 384, 540, 192, 54),
            Line("RACE COMPLETE", 768, 100, 384, 54),
            Line("领取奖励", 384, 200, 192, 54)
        ];

        NominationTranslation result = NominationTranslator.Translate(draft, lines, Width, Height);

        Assert.Equal(["enter", "claim"], result.Plan.Loops);
        Assert.Equal(2, result.Plan.AddLoops.Count);
        LoopDef first = result.Plan.AddLoops[0];
        Assert.Null(first.Until);
        Assert.Equal("confirm", first.Branches[0].Do);
        Assert.Equal("banner", first.Branches[^2].When);
        Assert.Equal("", first.Branches[^2].Do);
        Assert.Equal("same_loop", first.Branches[^1].Next);
        LoopDef last = result.Plan.AddLoops[1];
        Assert.Equal(PredicateOp.SignalPresent, last.Until!.Op);
        Assert.Equal("claim", last.Until.Source);
        Assert.Equal("dodge", last.Branches[0].Do);
        Assert.Equal("exit", last.Branches[^1].Next);
    }

    [Fact]
    public void Translate_EmptyLoopValue_CarriesPreviousGroup()
    {
        NominationDraft draft = Draft(
            ("career", "进行生涯模式", "confirm", "enter"),
            ("banner", "RACE COMPLETE", "confirm", ""),
            ("claim", "领取奖励", "confirm", "claim"));
        OcrLine[] lines =
        [
            Line("进行生涯模式", 384, 540, 192, 54),
            Line("RACE COMPLETE", 768, 100, 384, 54),
            Line("领取奖励", 384, 200, 192, 54)
        ];

        NominationTranslation result = NominationTranslator.Translate(draft, lines, Width, Height);

        Assert.Equal(["enter", "claim"], result.Plan.Loops);
        Assert.Equal(2, result.Plan.AddLoops.Count);
    }

    [Fact]
    public void Translate_NoLoopField_KeepsSingleLoopWithDefaultVerb()
    {
        NominationDraft draft = Draft(
            ("career", "进行生涯模式", "confirm", ""),
            ("banner", "RACE COMPLETE", "", ""));
        OcrLine[] lines =
        [
            Line("进行生涯模式", 384, 540, 192, 54),
            Line("RACE COMPLETE", 768, 100, 384, 54)
        ];

        NominationTranslation result = NominationTranslator.Translate(draft, lines, Width, Height);

        LoopDef loop = Assert.Single(result.Plan.AddLoops);
        Assert.Equal("nomination", loop.Id);
        Assert.Equal("confirm", loop.Branches[0].Do);
        Assert.Equal("banner", loop.Until!.Source);
    }

    [Fact]
    public void Translate_ActionStep_CompilesAndValidates()
    {
        NominationDraft draft = Draft(
            (" scan", "", "confirm", ""),
            (" claim", "领取奖励", "confirm", ""));
        OcrLine line = Line("领取奖励", 384, 200, 192, 54);

        NominationTranslation result = NominationTranslator.Translate(draft, [line], Width, Height);
        Assert.Empty(result.Unresolved);

        GameConfig source = ConfigLoader.Load(TestPaths.Example).Config!;
        string root = TestPaths.TempDir("nom-action");
        Directory.CreateDirectory(root);
        try
        {
            string output = Path.Combine(root, "game.compiled.ir.json");
            CompileResult compiled = IrCompiler.Compile(
                source, IrCompiler.FromPlan(result.Plan), output, false);

            Assert.True(compiled.Success, string.Join("; ", compiled.Errors));
            Assert.Empty(ConfigValidator.Validate(compiled.Config!));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static NominationDraft Draft(params (string Name, string Anchor)[] steps) =>
        Draft([.. steps.Select(x => (x.Name, x.Anchor, "", ""))]);

    private static NominationDraft Draft(
        params (string Name, string Anchor, string Verb, string Loop)[] steps)
    {
        List<NominationStep> list = [];
        for (int i = 0; i < steps.Length; i++)
        {
            list.Add(new NominationStep
            {
                Order = i + 1,
                Name = steps[i].Name,
                AnchorText = steps[i].Anchor,
                Verb = steps[i].Verb,
                Loop = steps[i].Loop,
                Confidence = NominationConfidence.High
            });
        }
        return new NominationDraft { GameId = "g", Steps = list };
    }

    private static OcrLine Line(string text, double x, double y, double w, double h) =>
        new("", text, 0.9, new OcrBox(text, x, y, w, h));
}
