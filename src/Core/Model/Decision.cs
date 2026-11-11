using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Model;

// Action为空表示本拍不动作，Next是去向，取值见三个常量或别的环id
// Reason是挂起/停机时的真实原因，空表示按Next的语义走
public sealed record Decision(ActionIntent? Action, BranchDef? Branch, string Next, string Reason = "")
{
    public const string SameLoop = "same_loop";
    public const string Exit = "exit";
    public const string Suspend = "suspend";
}
