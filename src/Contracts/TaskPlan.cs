namespace AutoGameAssistant.Contracts;

public sealed class TaskPlan
{
    public string Window { get; set; } = "";
    public string NextKey { get; set; } = "Right";
    public string BackKey { get; set; } = "Left";
    public List<string> ClaimAnchors { get; set; } = ["领取"];
    public int MaxCards { get; set; } = 30;
    public int StopAfterSame { get; set; } = 3;
    public bool ReturnToStart { get; set; } = true;
}
