using System.Text;
using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

public class PlanPatchTests
{
    private const string TwoStepPlan = """
        {
          "window": "Game",
          "pages": { "home": { "anchors": ["Home"] }, "menu": { "anchors": ["Menu"] } },
          "start_steps": [
            {
              "action": "wait",
              "expect": "home",
              "wait_ms": 1000
            },
            {
              "action": "click",
              "anchor": "Home",
              "expect": "menu"
            }
          ]
        }
        """;

    private static byte[] ToBytes(string text, bool bom) =>
        bom ? [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)] : Encoding.UTF8.GetBytes(text);

    private static string FromPatched(byte[] patched) =>
        Encoding.UTF8.GetString(patched).TrimStart('\uFEFF');

    private static PageActionStep WaitStep(string page) => new() { Action = "wait", Expect = page };

    [Fact]
    public void Replace_OnlyTargetStepChanges()
    {
        string text = TwoStepPlan;
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(text, bom: false),
            new PlanPatch("replace", "start_steps", 1, WaitStep("menu"), null, null, null));

        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.Patched);
        string patched = FromPatched(result.Patched!);

        // 前一步与目标步之前的原文必须逐字节保留
        using JsonDocument doc = JsonDocument.Parse(text);
        JsonElement.ArrayEnumerator en = doc.RootElement.GetProperty("start_steps").EnumerateArray();
        en.MoveNext();
        string raw0 = en.Current.GetRawText();
        en.MoveNext();
        string raw1 = en.Current.GetRawText();
        int idx = text.IndexOf(raw1, text.IndexOf(raw0, StringComparison.Ordinal) + raw0.Length, StringComparison.Ordinal);
        Assert.StartsWith(text[..idx], patched);

        Assert.DoesNotContain("\"click\"", patched, StringComparison.Ordinal);
        Assert.True(PageActionCompiler.Compile(patched).Success);
        PageActionPlan plan = AgaJson.ParsePageActionPlan(patched)!;
        Assert.Equal(2, plan.StartSteps.Count);
        Assert.Equal("wait", plan.StartSteps[1].Action);
        Assert.Equal("menu", plan.StartSteps[1].Expect);
    }

    [Fact]
    public void Insert_BeforeIndex_ShiftsRest()
    {
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("insert", "start_steps", 1, new PageActionStep { Action = "press", Key = "Escape" }, null, null, null));

        Assert.True(result.Success, result.Message);
        PageActionPlan plan = AgaJson.ParsePageActionPlan(FromPatched(result.Patched!))!;
        Assert.Equal(3, plan.StartSteps.Count);
        Assert.Equal("press", plan.StartSteps[1].Action);
        Assert.Equal("Escape", plan.StartSteps[1].Key);
        Assert.Equal("click", plan.StartSteps[2].Action);
    }

    [Fact]
    public void Insert_AtEnd_Appends()
    {
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("insert", "start_steps", 2, WaitStep("menu"), null, null, null));

        Assert.True(result.Success, result.Message);
        PageActionPlan plan = AgaJson.ParsePageActionPlan(FromPatched(result.Patched!))!;
        Assert.Equal(3, plan.StartSteps.Count);
        Assert.Equal("click", plan.StartSteps[1].Action);
        Assert.Equal("wait", plan.StartSteps[2].Action);
    }

    [Fact]
    public void Insert_IntoEmptyArray_Succeeds()
    {
        const string plan = """
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": []
            }
            """;
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(plan, bom: false),
            new PlanPatch("insert", "start_steps", 0, WaitStep("home"), null, null, null));

        Assert.True(result.Success, result.Message);
        PageActionPlan parsed = AgaJson.ParsePageActionPlan(FromPatched(result.Patched!))!;
        Assert.Single(parsed.StartSteps);
        Assert.Equal("wait", parsed.StartSteps[0].Action);
    }

    [Fact]
    public void Delete_MiddleAndLast_KeepJsonValid()
    {
        PlanPatchResult middle = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("delete", "start_steps", 0, null, null, null, null));
        Assert.True(middle.Success, middle.Message);
        PageActionPlan afterMiddle = AgaJson.ParsePageActionPlan(FromPatched(middle.Patched!))!;
        Assert.Single(afterMiddle.StartSteps);
        Assert.Equal("click", afterMiddle.StartSteps[0].Action);

        PlanPatchResult last = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("delete", "start_steps", 1, null, null, null, null));
        Assert.True(last.Success, last.Message);
        Assert.DoesNotContain(",,", FromPatched(last.Patched!), StringComparison.Ordinal);
        PageActionPlan afterLast = AgaJson.ParsePageActionPlan(FromPatched(last.Patched!))!;
        Assert.Single(afterLast.StartSteps);
        Assert.Equal("wait", afterLast.StartSteps[0].Action);
    }

    [Fact]
    public void BomCrlfAndComments_ArePreserved()
    {
        const string commented = """
            {
              // 根注释说明窗口来源
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] }, "menu": { "anchors": ["Menu"] } },
              "start_steps": [
                {
                  "action": "wait",
                  "expect": "home"
                },
                {
                  "action": "click",
                  "anchor": "Home",
                  "expect": "menu"
                }
              ]
            }
            """;
        string text = commented.Replace("\n", "\r\n");
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(text, bom: true),
            new PlanPatch("replace", "start_steps", 0, WaitStep("menu"), null, null, null));

        Assert.True(result.Success, result.Message);
        byte[] patched = result.Patched!;
        Assert.Equal(0xEF, patched[0]);
        Assert.Equal(0xBB, patched[1]);
        Assert.Equal(0xBF, patched[2]);
        string patchedText = FromPatched(patched);
        Assert.Contains("// 根注释说明窗口来源", patchedText, StringComparison.Ordinal);
        Assert.Contains("\r\n", patchedText, StringComparison.Ordinal);
        Assert.True(PageActionCompiler.Compile(patchedText).Success);
    }

    [Fact]
    public void Delete_BeforeCommentedElement_IsRejected()
    {
        const string commented = """
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                {
                  "action": "wait",
                  "expect": "home"
                }
                ,
                // 说明行
                {
                  "action": "click",
                  "anchor": "Home"
                }
              ]
            }
            """;
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(commented, bom: false),
            new PlanPatch("delete", "start_steps", 1, null, null, null, null));

        Assert.Equal(PlanPatchError.CommaScanFailed, result.Error);
        Assert.Null(result.Patched);
    }

    [Fact]
    public void MinIndex_Violation_IsRejected()
    {
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("replace", "start_steps", 0, WaitStep("home"), MinIndex: 2, null, null));

        Assert.Equal(PlanPatchError.MinIndexViolation, result.Error);
        Assert.Null(result.Patched);
    }

    [Fact]
    public void OutOfRange_And_BadOp_AreRejected()
    {
        PlanPatchResult range = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("replace", "start_steps", 5, WaitStep("home"), null, null, null));
        Assert.Equal(PlanPatchError.IndexOutOfRange, range.Error);

        PlanPatchResult op = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("move", "start_steps", 0, null, null, null, null));
        Assert.Equal(PlanPatchError.BadPatch, op.Error);
        Assert.Null(op.Patched);
    }

    [Fact]
    public void Replace_WithUnknownAction_FailsCompile()
    {
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("replace", "start_steps", 0, new PageActionStep { Action = "hover" }, null, null, null));

        Assert.Equal(PlanPatchError.CompileFailed, result.Error);
        Assert.NotEmpty(result.Errors);
        Assert.Null(result.Patched);
    }

    [Fact]
    public void LoopSteps_Section_IsPatchable()
    {
        const string plan = """
            {
              "window": "Game",
              "pages": { "home": { "anchors": ["Home"] } },
              "start_steps": [
                { "action": "wait", "expect": "home" }
              ],
              "loop": {
                "page": "home",
                "next_key": "Right",
                "steps": [
                  { "action": "click", "anchor": "Home", "expect": "menu" }
                ],
                "advance_steps": []
              }
            }
            """;
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(plan, bom: false),
            new PlanPatch("replace", "loop.steps", 0, new PageActionStep { Action = "press", Key = "Escape" }, null, null, null));

        Assert.True(result.Success, result.Message);
        PageActionPlan parsed = AgaJson.ParsePageActionPlan(FromPatched(result.Patched!))!;
        Assert.Single(parsed.Loop!.Steps);
        Assert.Equal("press", parsed.Loop.Steps[0].Action);
        Assert.Equal("wait", parsed.StartSteps[0].Action);
    }

    [Fact]
    public void DryRun_ReturnsPatchedWithoutCommitFlag()
    {
        PlanPatchResult result = PlanPatcher.Apply(
            ToBytes(TwoStepPlan, bom: false),
            new PlanPatch("replace", "start_steps", 1, WaitStep("menu"), null, null, DryRun: true));

        Assert.True(result.Success, result.Message);
        Assert.True(result.DryRun);
        Assert.NotNull(result.Patched);
        Assert.Contains("dry", result.OpSummary, StringComparison.OrdinalIgnoreCase);
    }
}
