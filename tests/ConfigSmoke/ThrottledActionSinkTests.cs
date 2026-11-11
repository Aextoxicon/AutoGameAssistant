using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
using AgaEvaluate = AutoGameAssistant.Core.Handlers.Evaluate;

namespace AutoGameAssistant.Tests;

public class ThrottledActionSinkTests
{
    private static ActionIr Policy(int keyIntervalMs, int cooldownMs, int jitterMs) => new()
    {
        KeyIntervalMs = keyIntervalMs,
        CooldownMs = cooldownMs,
        CooldownJitterMs = jitterMs
    };

    private static ActionIntent Act(string verb = "move_vec") => new(verb, 16);

    [Fact]
    public void Cooldown_Blocks_SameVerb_UntilWindowElapses()
    {
        long now = 0;
        var inner = new RecordingActionSink();
        var sink = new ThrottledActionSink(inner, Policy(0, 400, 0), 1, () => now);

        Assert.True(sink.Emit(Act()));

        now = 399;
        Assert.False(sink.Emit(Act()));

        now = 400;
        Assert.True(sink.Emit(Act()));

        Assert.Equal(2, inner.Recorded.Count);
        Assert.Equal(1, sink.Rejected);
    }

    [Fact]
    public void Cooldown_IsTrackedPerVerb()
    {
        long now = 0;
        var sink = new ThrottledActionSink(new RecordingActionSink(), Policy(0, 400, 400), 1, () => now);

        Assert.True(sink.Emit(Act("move_vec")));
        Assert.True(sink.Emit(Act("confirm")));
        Assert.False(sink.Emit(Act("move_vec")));
    }

    [Fact]
    public void KeyInterval_Blocks_SecondStrike_WithinWindow()
    {
        long now = 0;
        var sink = new ThrottledActionSink(new RecordingActionSink(), Policy(50, 0, 0), 1, () => now);

        Assert.True(sink.Emit(Act()));

        now = 49;
        Assert.False(sink.Emit(Act()));

        now = 50;
        Assert.True(sink.Emit(Act()));
    }

    [Fact]
    public void ZeroPolicy_DisablesThrottling()
    {
        long now = 0;
        var sink = new ThrottledActionSink(new RecordingActionSink(), Policy(0, 0, 0), 1, () => now);

        for (int i = 0; i < 5; i++)
        {
            Assert.True(sink.Emit(Act()));
        }

        Assert.Equal(0, sink.Rejected);
    }

    [Fact]
    public void SampledDelay_StaysWithinConfiguredRange()
    {
        long now = 0;
        long lastAccepted = -1;
        var sink = new ThrottledActionSink(new RecordingActionSink(), Policy(0, 400, 400), 20261114, () => now);

        for (int i = 0; i < 20000; i++)
        {
            now++;
            if (!sink.Emit(Act()))
            {
                continue;
            }

            if (lastAccepted >= 0)
            {
                Assert.InRange(now - lastAccepted, 400, 800);
            }

            lastAccepted = now;
        }

        Assert.True(sink.Accepted > 10);
    }

    [Fact]
    public void SameSeed_YieldsIdenticalAcceptSequence()
    {
        Assert.Equal(AcceptedTimes(42), AcceptedTimes(42));
    }

    [Fact]
    public void PerVerb_CooldownOverridesActionLevel()
    {
        var policy = new ActionIr
        {
            Verbs = [new VerbDef { Id = "confirm", CooldownMs = 1000, CooldownJitterMs = 0 }],
            KeyIntervalMs = 0,
            CooldownMs = 100,
            CooldownJitterMs = 0
        };
        long now = 0;
        var sink = new ThrottledActionSink(new RecordingActionSink(), policy, 1, () => now);

        Assert.True(sink.Emit(Act("confirm")));

        now = 500;
        Assert.False(sink.Emit(Act("confirm")));

        now = 999;
        Assert.False(sink.Emit(Act("confirm")));

        now = 1000;
        Assert.True(sink.Emit(Act("confirm")));

        // 未声明的动作仍走action层缺省
        now = 1050;
        Assert.True(sink.Emit(Act("move_vec")));
    }

    [Fact]
    public void PerVerb_CooldownZero_DisablesOnlyThatVerb()
    {
        var policy = new ActionIr
        {
            Verbs = [new VerbDef { Id = "move_vec", CooldownMs = 0 }],
            KeyIntervalMs = 0,
            CooldownMs = 400,
            CooldownJitterMs = 400
        };
        long now = 0;
        var sink = new ThrottledActionSink(new RecordingActionSink(), policy, 1, () => now);

        // 只写cooldown_ms:0，jitter不再继承，该动作完全不受冷却限制
        for (int i = 0; i < 5; i++)
        {
            Assert.True(sink.Emit(Act("move_vec")));
        }

        // 其他动作仍受action层冷却约束
        Assert.True(sink.Emit(Act("confirm")));
        Assert.False(sink.Emit(Act("confirm")));
    }

    [Fact]
    public void PerVerb_KeyIntervalOnlyTightens()
    {
        var policy = new ActionIr
        {
            Verbs = [new VerbDef { Id = "v1", KeyIntervalMs = 20 }],
            KeyIntervalMs = 50,
            CooldownMs = 0,
            CooldownJitterMs = 0
        };
        long now = 0;
        var sink = new ThrottledActionSink(new RecordingActionSink(), policy, 1, () => now);

        Assert.True(sink.Emit(Act("v1")));

        now = 49;
        Assert.False(sink.Emit(Act("v1")));

        now = 50;
        Assert.True(sink.Emit(Act("v1")));
    }

    [Fact]
    public void Decide_CarriesVerbBurst()
    {
        var config = new GameConfig
        {
            Action = new ActionIr
            {
                Verbs = [new VerbDef { Id = "move_vec", Burst = 3 }],
                Atomic = new AtomicActionDef { MaxMs = 80 }
            },
            CoordinateTable = new CoordinateTable { MoveVec = new MoveVecDef { PwmMs = 16 } },
            Loop =
            [
                new LoopDef
                {
                    Id = "l1",
                    Status = ExperienceStatus.Verified,
                    Branches = [new BranchDef { When = "else", Next = "same_loop" }]
                }
            ]
        };

        ActionIntent? intent = AgaEvaluate.Decide(config, [new Observation("distance", "10", State.Success)])?.Action;

        Assert.NotNull(intent);
        Assert.Equal(3, intent.Value.Burst);
        Assert.Equal(16, intent.Value.HoldMs);
    }

    [Fact]
    public void InnerSink_ReceivesOnlyAcceptedActions()
    {
        long now = 0;
        var inner = new RecordingActionSink();
        var sink = new ThrottledActionSink(inner, Policy(50, 400, 400), 9, () => now);

        for (int i = 0; i < 5000; i++)
        {
            now += 3;
            sink.Emit(i % 7 == 0 ? Act("confirm") : Act());
        }

        Assert.Equal(sink.Accepted, inner.Recorded.Count);
        Assert.Equal(5000, sink.Accepted + sink.Rejected);
    }

    [Fact]
    public void TickLoop_Marks_ThrottledTicks_And_ReplayStillMatches()
    {
        LoadResult load = ConfigLoader.Load(FindConfig());
        long now = 1000;
        var inner = new RecordingActionSink();
        var sink = new ThrottledActionSink(inner, load.Config!.Action, 7, () => now);
        var context = new EpisodeContext
        {
            Config = load.Config,
            Frames = new FakeFrameSource(),
            Actions = sink
        };

        EpisodeResult result = new TickLoop().Run(context, 5);

        Assert.Equal(1, result.Actions);
        Assert.Equal(4, sink.Rejected);
        Assert.Equal(4, result.Events.Count(x => x.Reason == "throttled"));
        Assert.True(TextReplay.Verify(load.Config, result.Events, inner.Recorded));
    }

    private static List<long> AcceptedTimes(ulong seed)
    {
        long now = 0;
        var sink = new ThrottledActionSink(new RecordingActionSink(), Policy(0, 400, 400), seed, () => now);
        List<long> accepted = [];

        for (long t = 0; t < 6000; t += 7)
        {
            now = t;
            if (sink.Emit(Act()))
            {
                accepted.Add(t);
            }
        }

        return accepted;
    }

    private static string FindConfig()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", "game.example.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到config/game.example.json");
    }
}
