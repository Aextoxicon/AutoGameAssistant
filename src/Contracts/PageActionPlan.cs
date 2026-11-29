namespace AutoGameAssistant.Contracts;

public sealed class PageActionPlan
{
    public string Window { get; set; } = "";
    public Dictionary<string, PageActionPage> Pages { get; set; } = [];
    public List<PageActionStep> StartSteps { get; set; } = [];
    public PageActionLoop? Loop { get; set; }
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
    public List<PageActionStep> Steps { get; set; } = [];
}

public sealed class PageActionStep
{
    public string Action { get; set; } = "";
    public string? Anchor { get; set; }
    public List<string> Anchors { get; set; } = [];
    public string? Key { get; set; }
    public int Times { get; set; } = 1;
    public bool Optional { get; set; }
    public string? Expect { get; set; }
    public string? SkipIfPage { get; set; }
    public string Selection { get; set; } = "unique";
    public int WaitMs { get; set; }
    public double[]? BackPct { get; set; }
}
