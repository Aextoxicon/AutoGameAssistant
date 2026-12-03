using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Core.Handlers;

// 按分支表取第一条guard成立的，else只做兜底
// until成立按出口办，拍数用完按on_table_miss办
public static class Evaluate
{
    private const string DefaultVerb = "move_vec";

    public static Decision? Decide(
        GameConfig config,
        IReadOnlyList<Observation> observations,
        string? loopId = null,
        int ticksInLoop = 0,
        IReadOnlyList<ObservedElement>? elements = null)
    {
        LoopDef? loop = ResolveLoop(config, loopId);
        if (loop is null)
        {
            return null;
        }

        if (loop.Until is not null
            && ObservationPredicate.Evaluate(loop.Until, observations) == State.Success)
        {
            return new Decision(null, null, Decision.Exit);
        }

        if (ticksInLoop >= loop.MaxTicks)
        {
            return new Decision(null, null, loop.OnTableMiss, FailureCodes.MaxTicks);
        }

        BranchDef? branch = Select(loop, observations);
        if (branch is null)
        {
            return new Decision(null, null, loop.OnTableMiss, FailureCodes.TableMiss);
        }

        // 跳转那一拍不动作，去向交调用方处理，避免刚切完界面又按新环出招
        if (!branch.Next.Equals(Decision.SameLoop, StringComparison.Ordinal))
        {
            return new Decision(null, branch, branch.Next);
        }

        string doId = string.IsNullOrWhiteSpace(branch.Do) ? DefaultVerb : branch.Do;
        NamedActionDef? named = config.Action.Actions.FirstOrDefault(
            x => x.Id.Equals(doId, StringComparison.Ordinal));
        string verbId = named is not null ? named.Verb : doId;
        VerbDef? verb = config.Action.Verbs.FirstOrDefault(
            x => x.Id.Equals(verbId, StringComparison.Ordinal));
        if (verb is null)
        {
            return new Decision(null, branch, Decision.Suspend, FailureCodes.VerbMissing);
        }

        double dx = 0;
        double dy = 0;
        if (!string.IsNullOrWhiteSpace(branch.ServoSignal))
        {
            ObservedElement? servo = elements?.FirstOrDefault(
                x => x.Id.Equals(branch.ServoSignal, StringComparison.Ordinal));
            if (servo is null || servo.State != State.Success
                || servo.CentroidX is not { } cx || servo.CentroidY is not { } cy)
            {
                return new Decision(null, branch, Decision.Suspend, FailureCodes.ServoUnavailable);
            }

            ServoCommand command = new ServoController().SteerNormalized(cx, cy);
            if (command.InDeadzone) { return new Decision(null, branch, Decision.SameLoop); }
            dx = command.Dx;
            dy = command.Dy;
        }

        // 只有move_vec按摇杆占空比触发，其余动作按原子动作上限按住
        int holdMs = verb.Id.Equals(DefaultVerb, StringComparison.Ordinal)
            ? Math.Min(config.Action.Atomic.MaxMs, config.CoordinateTable.MoveVec.PwmMs)
            : config.Action.Atomic.MaxMs;

        // 具名动作自带点击目标，未命中时沿用分支字段
        string clickTarget = named is not null ? named.ClickTarget : branch.ClickTarget;

        // 点击类分支要框中心，元素没在本拍识别出来就不点
        double? clickX = null;
        double? clickY = null;
        if (!string.IsNullOrWhiteSpace(clickTarget))
        {
            ObservedElement? target = elements?.FirstOrDefault(
                x => x.Id.Equals(clickTarget, StringComparison.Ordinal));
            if (target is null || target.State != State.Success)
            {
                return new Decision(null, branch, Decision.Suspend, FailureCodes.ClickTargetAbsent);
            }

            clickX = target.Box.X + target.Box.W / 2;
            clickY = target.Box.Y + target.Box.H / 2;
        }

        return new Decision(
            new ActionIntent(verb.Id, holdMs, verb.Burst, clickX, clickY, dx, dy),
            branch, Decision.SameLoop);
    }

    // 未指定环时取第一条verified，保持单环配置与旧测试的行为
    private static LoopDef? ResolveLoop(GameConfig config, string? loopId) =>
        string.IsNullOrEmpty(loopId)
            ? config.Loop.FirstOrDefault(x => x.Status == ExperienceStatus.Verified)
            : config.Loop.FirstOrDefault(x => x.Id.Equals(loopId, StringComparison.Ordinal));

    private static BranchDef? Select(LoopDef loop, IReadOnlyList<Observation> observations)
    {
        BranchDef? fallback = null;
        foreach (BranchDef branch in loop.Branches)
        {
            if (branch.When.Equals("else", StringComparison.Ordinal))
            {
                fallback ??= branch;
                continue;
            }

            if (ObservationPredicate.Evaluate(branch.Guard, observations) == State.Success)
            {
                return branch;
            }
        }

        return fallback;
    }
}
