using AutoGameAssistant.Contracts;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace AutoGameAssistant.Tests;

public class LocalModelServerTests
{
    [Fact]
    public async Task StubServer_BecomesReady_GeneratesCanned_AndKillTransitions()
    {
        ModelServerSpec spec = ModelServerSpec.ForLlamaServer(8080, "m.gguf");

        using LocalModelServer server = LocalModelServer.Spawn(
            spec, _ => new StubModelRuntime(healthy: true, canned: "{\"ok\":true}"));

        Assert.True(server.IsReady);
        Assert.True(server.IsRunning);

        string result = await server.GenerateAsync("/completion", "{}");
        Assert.Equal("{\"ok\":true}", result);

        await server.KillAsync();
        Assert.False(server.IsRunning);
    }

    [Fact]
    public void Spawn_Throws_WhenRuntimeExitsBeforeReady()
    {
        ModelServerSpec spec = ModelServerSpec.ForLlamaServer(8080, "m.gguf");

        Assert.Throws<ModelServerException>(() => LocalModelServer.Spawn(
            spec, _ =>
            {
                var stub = new StubModelRuntime();
                stub.IsAlive = false;
                return stub;
            }));
    }

    [Fact]
    public void Spawn_Throws_WhenHealthNeverReady_WithinTimeout()
    {
        var spec = new ModelServerSpec
        {
            ExePath = "llama-server",
            Port = 9999,
            StartupTimeoutMs = 200,
            PollIntervalMs = 50
        };

        Assert.Throws<ModelServerException>(() => LocalModelServer.Spawn(
            spec, _ => new StubModelRuntime(healthy: false)));
    }

    [Fact]
    public void Spawn_StartupFailure_StillKillsAndDisposesRuntime()
    {
        ModelServerSpec spec = ModelServerSpec.ForLlamaServer(8080, "m.gguf");
        var runtime = new RecordingRuntime { Alive = false };

        Assert.Throws<ModelServerException>(() => LocalModelServer.Spawn(spec, _ => runtime));

        Assert.Equal(1, runtime.KillCount);
        Assert.Equal(1, runtime.DisposeCount);
    }

    [Fact]
    public void Spawn_TimeoutFailure_StillKillsAndDisposesRuntime()
    {
        var spec = new ModelServerSpec
        {
            ExePath = "llama-server",
            Port = 9999,
            StartupTimeoutMs = 200,
            PollIntervalMs = 50
        };
        var runtime = new RecordingRuntime { Alive = true, Healthy = false };

        Assert.Throws<ModelServerException>(() => LocalModelServer.Spawn(spec, _ => runtime));

        Assert.Equal(1, runtime.KillCount);
        Assert.Equal(1, runtime.DisposeCount);
    }

    [Fact]
    public async Task KillAsync_AlsoDisposesRuntime_AndIsIdempotent()
    {
        ModelServerSpec spec = ModelServerSpec.ForLlamaServer(8080, "m.gguf");
        var runtime = new RecordingRuntime { Alive = true, Healthy = true };
        LocalModelServer server = LocalModelServer.Spawn(spec, _ => runtime);

        await server.KillAsync();
        await server.KillAsync();
        server.Dispose();

        Assert.Equal(1, runtime.KillCount);
        Assert.Equal(1, runtime.DisposeCount);
        Assert.False(server.IsRunning);
    }

    [Fact]
    public void RealRuntime_Starts_And_Kill_TransitionsAliveFlag()
    {
        var spec = new ModelServerSpec
        {
            ExePath = "cmd",
            Arguments = "/c ping -n 3 127.0.0.1",
            Port = 8080
        };

        using IModelRuntime runtime = RealModelRuntime.Start(spec);
        Assert.True(runtime.IsAlive);

        runtime.Kill();
        Assert.False(runtime.IsAlive);
    }

    // 记录清理调用，验证启动失败/超时路径不漏进程
    private sealed class RecordingRuntime : IModelRuntime
    {
        public bool Alive { get; set; }
        public bool Healthy { get; set; }
        public int KillCount { get; private set; }
        public int DisposeCount { get; private set; }

        public bool IsAlive => Alive;

        public ValueTask<bool> HealthAsync(CancellationToken ct) => new(Healthy && Alive);

        public ValueTask<string> GenerateAsync(string endpoint, string requestJson, CancellationToken ct) =>
            new("{}");

        public void Kill()
        {
            KillCount++;
            Alive = false;
        }

        public void Dispose() => DisposeCount++;
    }
}
