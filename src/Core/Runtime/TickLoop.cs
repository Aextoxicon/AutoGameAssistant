using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Handlers;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 每tick取帧→健康门→结上一拍断言→决策→发动作→跳转→记trace
// 动作发出后要等下一帧才知道结果，所以断言永远晚一拍
public sealed class TickLoop
{
    // 最近20个已结算的断言，至少攒满8个才判熔断
    private const int CircuitWindow = 20;
    private const int CircuitMinSamples = 8;

    public EpisodeResult Run(EpisodeContext context, int maxTicks)
    {
        List<TraceEvent> events = [];
        List<FailureTick> failures = [];
        FailureTick? stopReason = null;
        int actionCount = 0;
        bool suspended = false;
        string loopId = context.LoopId.Length > 0
            ? context.LoopId
            : context.Config.Loop
                .FirstOrDefault(x => x.Status == ExperienceStatus.Verified)?.Id ?? "";
        List<Observation> observations = [];
        List<Predicate>? pending = null;
        int ticksInLoop = 0;
        int settleRemaining = 0;
        long tick = 0;
        State assert = State.Success;
        bool asserted = false;
        // 熔断只看已结算的断言，没有断言的拍（空转/跳转/无动作）不进窗口，免得稀释比率
        Queue<bool> recent = new();

        while (tick < maxTicks)
        {
            observations = [.. context.Frames.Next(tick)];
            observations.AddRange(context.Detectors.Probe(tick));

            // 传感器出问题了立刻停：再跑下去元素只会全Absent，与画面真没东西同形
            // 这一步必须在决策前，否则接真输入后OCR失灵会变成真的乱按键
            string? health = HealthGate.Check(observations);
            if (health is not null)
            {
                suspended = true;
                stopReason = Fail(
                    Emit(EventKind.Health, RunState.Suspended, State.Fail, false, null, health),
                    FailureCategory.Fault, false);
                break;
            }

            // 上一拍发出的动作，用这一拍的帧结算
            if (pending is not null)
            {
                assert = Assert.CheckAfter(pending, observations);
                asserted = true;
                pending = null;

                RecordDecision(assert != State.Success);

                // 窗口内失败率超线立刻熔断，本拍不再自救也不再按旧画面出招
                if (assert != State.Success && CircuitBroken())
                {
                    suspended = true;
                    stopReason = Fail(
                        Emit(
                            assert == State.Fail ? EventKind.Assert : EventKind.Gap,
                            RunState.Halted, assert, asserted, null, FailureCodes.CircuitBreak),
                        assert == State.Fail ? FailureCategory.Fault : FailureCategory.Gap, false);
                    break;
                }

                if (assert == State.Fail)
                {
                    // 先定去路再记trace，机器状态要反映最终结果
                    (LoopDef? rescue, RunState failState, string failCode) = PlanFallback();
                    FailureTick failed = Fail(
                        Emit(EventKind.Assert, failState, assert, asserted, null, failCode),
                        FailureCategory.Fault, rescue is not null);

                    if (rescue is null)
                    {
                        suspended = true;
                        stopReason = failed;
                        break;
                    }

                    // 自救跳转至少空转一拍，失败那帧的残影不能拿来决策
                    loopId = rescue.Id;
                    ticksInLoop = 0;
                    settleRemaining = Math.Max(1, rescue.EnterSettleTicks);
                    tick++;
                    assert = State.Success;
                    asserted = false;
                    continue;
                }
            }

            // 刚切进来的环先空转，过场期间画面还是上一环的
            if (settleRemaining > 0)
            {
                settleRemaining--;
                ticksInLoop++;
                Emit(EventKind.Tick, RunState.Running, assert, asserted, null, "settle");
                tick++;
                assert = State.Success;
                asserted = false;
                continue;
            }

            Decision? decision = Evaluate.Decide(
                context.Config, observations, loopId, ticksInLoop, context.Frames.LastFrame?.Elements);
            ticksInLoop++;

            if (decision is not null && !decision.Next.Equals(Decision.SameLoop, StringComparison.Ordinal))
            {
                if (decision.Next.Equals(Decision.Exit, StringComparison.Ordinal))
                {
                    Emit(EventKind.Episode, RunState.Running, assert, asserted, null, Decision.Exit);
                    break;
                }

                if (decision.Next.Equals(Decision.Suspend, StringComparison.Ordinal))
                {
                    suspended = true;
                    // 决策层带下来的原因优先，空则按显式挂起记
                    string suspendReason = decision.Reason.Length > 0
                        ? decision.Reason
                        : FailureCodes.SuspendRequested;
                    stopReason = Fail(
                        Emit(EventKind.State, RunState.Suspended, assert, asserted, null, suspendReason),
                        FailureCategory.Fault, true);
                    break;
                }

                LoopDef? target = context.Config.Loop.FirstOrDefault(
                    x => x.Id.Equals(decision.Next, StringComparison.Ordinal));
                if (target is null)
                {
                    suspended = true;
                    stopReason = Fail(
                        Emit(EventKind.State, RunState.Suspended, assert, asserted, null, FailureCodes.JumpTargetMissing),
                        FailureCategory.Fault, true);
                    break;
                }

                // 跳转这条记录仍属旧环，回放按旧环重算才能得出同一条去向
                Emit(EventKind.State, RunState.Running, assert, asserted, null, $"loop:{target.Id}");
                loopId = target.Id;
                ticksInLoop = 0;
                settleRemaining = Math.Max(0, target.EnterSettleTicks);
                tick++;
                assert = State.Success;
                asserted = false;
                continue;
            }

            ActionIntent? action = decision?.Action;
            bool sent = action is not null && context.Actions.Emit(action.Value);
            if (sent)
            {
                actionCount++;
            }

            // 期望先挂账，下一拍结账，分支没写就回落全局assert_after
            if (action is not null)
            {
                pending = decision?.Branch is { } branch && branch.Expect.Count > 0
                    ? branch.Expect
                    : context.Config.Action.Atomic.AssertAfter;
            }

            RunState machineState = RunState.Running;
            // 出口没发出去也要留痕，原因取自出口
            EventKind kind = sent ? EventKind.Branch : EventKind.Tick;
            string? reason = action is null || sent ? null : context.Actions.LastRefusal;

            // gap本拍的trace先记下来，FailureTick与它同源派生
            if (assert == State.Warn)
            {
                string fingerprint = $"{loopId}:{PrimaryOf(observations).SignalId}:{assert}";
                if (!context.Session.IsKnownGap(fingerprint))
                {
                    context.Session.EnqueueGap(fingerprint);
                }

                bool reached = context.Session.RecordGap(fingerprint);
                kind = EventKind.Gap;
                if (reached)
                {
                    suspended = true;
                    machineState = RunState.Suspended;
                    reason = FailureCodes.ConsecutiveGap;
                }
            }

            TraceEvent gapTrace = Emit(kind, machineState, assert, asserted, action?.Verb, reason, sent);
            // 未达阈值的gap也留痕，报告要能看出累积过程，达阈值那拍同时当停机原因
            if (assert == State.Warn)
            {
                FailureTick gapTick = Fail(gapTrace, FailureCategory.Gap, !suspended);
                if (suspended) { stopReason = gapTick; }
            }

            if (suspended)
            {
                break;
            }

            tick++;
            assert = State.Success;
            asserted = false;
        }

        FailureReport report = new(
            suspended, stopReason, failures,
            failures.Count(x => x.Category == FailureCategory.Gap),
            context.Session.RecalibrationUsed, []);
        return new EpisodeResult(events.Count, actionCount, suspended, events, report);

        // 样本不足时比率没有意义，宁可晚判也不要在开头就停
        void RecordDecision(bool failed)
        {
            recent.Enqueue(failed);
            while (recent.Count > CircuitWindow) { recent.Dequeue(); }
        }

        bool CircuitBroken()
        {
            if (recent.Count < CircuitMinSamples)
            {
                return false;
            }

            int fails = 0;
            foreach (bool failed in recent)
            {
                if (failed) { fails++; }
            }

            return (double)fails / recent.Count
                > context.Config.FailurePolicy.Escalation.CircuitBreakFailRate;
        }

        // 断言失败的去路：目标只认环id，命中且额度未用尽才自救，否则给出停机状态与原因
        (LoopDef? Target, RunState State, string Code) PlanFallback()
        {
            if (!context.Config.Action.OnAssertFail.Immediate.Equals(
                FailActionDef.FallbackDefensive, StringComparison.Ordinal))
            {
                return (null, RunState.Suspended, FailureCodes.ExpectUnverifiable);
            }

            LoopDef? target = context.Config.Loop.FirstOrDefault(x =>
                x.Id.Equals(context.Config.FailurePolicy.FallbackDefensive, StringComparison.Ordinal));
            if (target is null)
            {
                return (null, RunState.Suspended, FailureCodes.FallbackUnavailable);
            }

            return context.Session.TryConsumeRetry()
                ? (target, RunState.Fallback, FailureCodes.ExpectUnverifiable)
                : (null, RunState.Halted, FailureCodes.FallbackExhausted);
        }

        // 由失败拍的同一条trace派生，不另写一份真相，流转拍不调用本函数
        FailureTick Fail(TraceEvent source, FailureCategory category, bool recoverable)
        {
            var tickFailure = new FailureTick(
                source.Reason ?? "", category, recoverable,
                source.Tick, source.LoopId, source.SignalId ?? "", source.Assert);
            failures.Add(tickFailure);
            return tickFailure;
        }

        // 健康挂起、跳转与断言挂起共用一条记录路径，保证trace形状一致
        TraceEvent Emit(
            EventKind kind, RunState machineState, State assertState,
            bool assertedNow, string? actionVerb, string? reason, bool sentNow = false)
        {
            Observation primary = PrimaryOf(observations);
            var traceEvent = new TraceEvent
            {
                Tick = tick,
                LoopId = loopId,
                Kind = kind,
                SignalId = primary.SignalId,
                Value = primary.Value,
                Tri = primary.Tri,
                MachineState = machineState,
                Assert = assertState,
                Asserted = assertedNow,
                Action = actionVerb ?? "",
                Sent = sentNow,
                Reason = reason,
                ManifestHash = context.Manifest.ContentHash,
                Signals = [.. observations.Select(x => ToTraced(x, context.Frames.LastFrame?.Elements))]
            };

            events.Add(traceEvent);
            context.Trace.Append(traceEvent);
            return traceEvent;
        }
    }

    // 帧源异常给出空向量时也要能记账，索引0不是永远存在
    private static Observation PrimaryOf(IReadOnlyList<Observation> observations) =>
        observations.Count > 0 ? observations[0] : new Observation("", "", State.Warn);

    private static TracedSignal ToTraced(
        Observation observation, IReadOnlyList<ObservedElement>? elements)
    {
        ElementBox? box = elements
            ?.FirstOrDefault(x => x.Id.Equals(observation.SignalId, StringComparison.Ordinal))?.Box;

        return new TracedSignal
        {
            SignalId = observation.SignalId,
            RoiId = observation.RoiId,
            Value = observation.Value,
            Tri = observation.Tri,
            Box = box is null ? null : [box.Value.X, box.Value.Y, box.Value.W, box.Value.H]
        };
    }
}
