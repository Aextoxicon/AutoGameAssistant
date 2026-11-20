using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

// plan的loops留空时按add_loops顺序兜底，否则整份计划编不出流程
public class LoopOrderFallbackTests
{
    [Fact]
    public void EnsureLoopOrder_EmptyLoopsFillsFromAddLoops()
    {
        IrSelection selection = new([], [], [], [], AddLoops:
        [
            new LoopDef { Id = "a" },
            new LoopDef { Id = "b" }
        ]);

        IrSelection result = IrCompiler.EnsureLoopOrder(selection, out bool derived);

        Assert.True(derived);
        Assert.Equal(["a", "b"], result.LoopOrder);
    }

    [Fact]
    public void EnsureLoopOrder_ExplicitLoopsUntouched()
    {
        IrSelection selection = new([], [], [], ["b", "a"], AddLoops:
        [
            new LoopDef { Id = "a" },
            new LoopDef { Id = "b" }
        ]);

        IrSelection result = IrCompiler.EnsureLoopOrder(selection, out bool derived);

        Assert.False(derived);
        Assert.Equal(["b", "a"], result.LoopOrder);
    }

    // 既没loops也没add_loops时保持为空，交给上层报错
    [Fact]
    public void EnsureLoopOrder_BothEmptyStaysEmpty()
    {
        IrSelection result = IrCompiler.EnsureLoopOrder(IrSelection.Empty, out bool derived);

        Assert.False(derived);
        Assert.Empty(result.LoopOrder);
    }
}
