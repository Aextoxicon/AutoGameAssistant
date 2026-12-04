namespace AutoGameAssistant.Contracts;

public sealed class PageActionPlan
{
    public string Window { get; set; } = "";
    // 右上角关闭/跳过按钮的公用坐标，close动作默认点这里
    public double[] ClosePct { get; set; } = [0.96, 0.058];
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
    // 点击区域顺序x,y,w,h
    public double[]? RegionPct { get; set; }
    // 防连点
    public int CooldownMs { get; set; } = 2000;
    public int DelayMs { get; set; }
    public List<string> ExcludePages { get; set; } = [];
}

public sealed class GlobalPixelRule
{
    // 检测区域顺序x,y,w,h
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
    public bool DoublePress { get; set; }
    // 默认80ms
    public int PressGapMs { get; set; } = 80;
    // 按住时长，0表示点按
    public int HoldMs { get; set; }
    // 大于0时按该间隔重复press/next/click_at，直到expect页出现或timeout_ms耗尽
    public int IntervalMs { get; set; }
    public int TimeoutMs { get; set; }
    public bool Optional { get; set; }
    // click_if在条件锚点命中时点击，unless为真时反转条件
    public bool Unless { get; set; }
    public string? Expect { get; set; }
    public List<string> ExpectAny { get; set; } = [];
    public List<string> TimeoutExpectAny { get; set; } = [];
    public string? SkipIfPage { get; set; }
    public List<string> SkipIfPages { get; set; } = [];
    public string? ReturnPage { get; set; }
    public string Selection { get; set; } = "unique";
    public int WaitMs { get; set; }
    // wait按裸锚点文本轮询:until_gone为真时等锚点消失，否则等锚点出现
    public bool UntilGone { get; set; }
    public double[]? BackPct { get; set; }
    // drag两端为客户区pct(0~1)
    public double[]? FromPct { get; set; }
    public double[]? ToPct { get; set; }
    public int DragMs { get; set; } = 500;
    // mouse_move的相对位移像素，模拟裸鼠标移动转视角
    public int Dx { get; set; }
    public int Dy { get; set; }
}
