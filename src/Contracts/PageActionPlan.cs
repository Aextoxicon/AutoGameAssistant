namespace AutoGameAssistant.Contracts;

public sealed class PageActionPlan
{
    public string Window { get; set; } = "";
    public Dictionary<string, PageActionPage> Pages { get; set; } = [];
    public List<PageActionStep> StartSteps { get; set; } = [];
    public PageActionLoop? Loop { get; set; }
    public List<GlobalClickRule> GlobalClicks { get; set; } = [];
    public List<GlobalPixelRule> GlobalPixels { get; set; } = [];
    public List<GlobalKeyRule> GlobalKeys { get; set; } = [];
}

public sealed class GlobalKeyRule
{
    public List<string> Anchors { get; set; } = [];
    public string Key { get; set; } = "";
    public int CooldownMs { get; set; } = 2000;
    public List<string> ExcludePages { get; set; } = [];
    public double[]? RegionPct { get; set; }
}

public sealed class GlobalClickRule
{
    public List<string> Anchors { get; set; } = [];
    // 客户区归一化区域，顺序x,y,w,h，只点这个区域内的锚点
    public double[]? RegionPct { get; set; }
    // 同一规则两次点击的最小间隔，防连点
    public int CooldownMs { get; set; } = 2000;
    public int DelayMs { get; set; }
    // 这些页面不触发全局点击
    public List<string> ExcludePages { get; set; } = [];
}

public sealed class GlobalPixelRule
{
    // 只在指定客户区区域内检测颜色，顺序x,y,w,h
    public double[] RegionPct { get; set; } = [];
    public double[] HsvMin { get; set; } = [];
    public double[] HsvMax { get; set; } = [];
    public double MinRatio { get; set; } = 0.05;
    public int CooldownMs { get; set; } = 2000;
    public List<string> ExcludePages { get; set; } = [];
    // 命中后点击的固定客户区坐标
    public double[] AtPct { get; set; } = [];
}

public sealed class PageActionPage
{
    public List<string> Anchors { get; set; } = [];
    public double[]? IdentityPct { get; set; }
}

public sealed class PageActionLoop
{
    public string Page { get; set; } = "";
    public int MaxIterations { get; set; } = 60;
    public string NextKey { get; set; } = "Right";
    public string BackKey { get; set; } = "Left";
    public bool ReturnToStart { get; set; } = true;
    public bool RequireAdvanceChange { get; set; }
    public List<PageActionStep> Steps { get; set; } = [];
    public List<PageActionStep> AdvanceSteps { get; set; } = [];
}

public sealed class PageActionStep
{
    public string Action { get; set; } = "";
    public string? Anchor { get; set; }
    public List<string> Anchors { get; set; } = [];
    public double[]? AtPct { get; set; }
    public string? Key { get; set; }
    public int Times { get; set; } = 1;
    // 每次press发两次按键，间隔80ms
    public bool DoublePress { get; set; }
    // 同一组双击内两次按键的间隔
    public int PressGapMs { get; set; } = 80;
    // 大于0时按该间隔重复press，直到expect页出现或timeout_ms耗尽
    public int IntervalMs { get; set; }
    public int TimeoutMs { get; set; }
    public bool Optional { get; set; }
    // click_if 在条件锚点命中时点击，unless 为真时反转条件
    public bool Unless { get; set; }
    public string? Expect { get; set; }
    public List<string> ExpectAny { get; set; } = [];
    public List<string> TimeoutExpectAny { get; set; } = [];
    public string? SkipIfPage { get; set; }
    public List<string> SkipIfPages { get; set; } = [];
    public string? ReturnPage { get; set; }
    public string Selection { get; set; } = "unique";
    public int WaitMs { get; set; }
    public double[]? BackPct { get; set; }
}
