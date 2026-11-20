using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

// 网页模型产出的plan常带围栏或前后说明，解析要容忍
public class PlanParseTests
{
    [Fact]
    public void ParsePlan_AcceptsCodeFence()
    {
        CompilePlan? plan = AgaJson.ParsePlan(
            "```json\n{\"loops\":[\"a\"],\"keep_elements\":[\"x\"]}\n```");

        Assert.NotNull(plan);
        Assert.Equal(["a"], plan.Loops);
        Assert.Equal(["x"], plan.KeepElements);
    }

    [Fact]
    public void ParsePlan_AcceptsSurroundingProse()
    {
        CompilePlan? plan = AgaJson.ParsePlan("方案如下：\n{\"loops\":[\"a\"]}\n希望有帮助。");

        Assert.NotNull(plan);
        Assert.Equal(["a"], plan.Loops);
    }

    [Fact]
    public void ParsePlan_PlainJsonStillWorks()
    {
        CompilePlan? plan = AgaJson.ParsePlan("{\"loops\":[\"a\"]}");

        Assert.Equal(["a"], plan!.Loops);
    }

    // 模型常把until写成空串，应理解为没有退出条件，而不是解析失败
    [Fact]
    public void ParsePlan_EmptyUntilStringBecomesNull()
    {
        CompilePlan? plan = AgaJson.ParsePlan(
            "{\"loops\":[\"n\"],\"add_loops\":[{\"id\":\"n\",\"until\":\"\"}]}");

        LoopDef loop = Assert.Single(plan!.AddLoops!);
        Assert.Null(loop.Until);
    }

    // 裸id按SignalPresent补成断言对象
    [Fact]
    public void ParsePlan_BareIdUntilBecomesPredicate()
    {
        CompilePlan? plan = AgaJson.ParsePlan(
            "{\"add_loops\":[{\"id\":\"n\",\"until\":\"text_ready\"}]}");

        LoopDef loop = Assert.Single(plan!.AddLoops!);
        Assert.Equal("text_ready", loop.Until!.Source);
        Assert.Equal(PredicateOp.SignalPresent, loop.Until.Op);
    }

    [Fact]
    public void ParsePlan_StringGuardsAndExpectBecomePredicates()
    {
        CompilePlan? plan = AgaJson.ParsePlan(
            "{\"add_loops\":[{\"id\":\"n\",\"guards\":[\"g1\"]," +
            "\"branches\":[{\"when\":\"else\",\"guard\":\"b1\",\"expect\":[\"e1\"],\"next\":\"exit\"}]}]}");

        LoopDef loop = Assert.Single(plan!.AddLoops!);
        Assert.Equal("g1", Assert.Single(loop.Guards).Source);
        BranchDef branch = Assert.Single(loop.Branches);
        Assert.Equal("b1", branch.Guard!.Source);
        Assert.Equal("e1", Assert.Single(branch.Expect).Source);
    }

    // 已经是正确对象的until不能被改写
    [Fact]
    public void ParsePlan_ObjectUntilKeptAsIs()
    {
        CompilePlan? plan = AgaJson.ParsePlan(
            "{\"add_loops\":[{\"id\":\"n\",\"until\":{\"op\":\"OcrContains\"," +
            "\"source\":\"roi1\",\"text\":\"完成\",\"negate\":true}}]}");

        LoopDef loop = Assert.Single(plan!.AddLoops!);
        Assert.Equal(PredicateOp.OcrContains, loop.Until!.Op);
        Assert.Equal("roi1", loop.Until.Source);
        Assert.Equal("完成", loop.Until.Text);
        Assert.True(loop.Until.Negate);
    }
}
