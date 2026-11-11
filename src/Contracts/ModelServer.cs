using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace AutoGameAssistant.Contracts;

public sealed class ModelServerException : Exception
{
    public ModelServerException(string message) : base(message)
    {
    }
}

public sealed record ModelServerSpec
{
    public string ExePath { get; init; } = "llama-server";
    public string Arguments { get; init; } = "";
    public int Port { get; init; } = 8080;
    public string HealthPath { get; init; } = "/health";
    public int StartupTimeoutMs { get; init; } = 60_000;
    public int PollIntervalMs { get; init; } = 500;
    public int GenerateTimeoutMs { get; init; } = 30_000;

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public static ModelServerSpec ForLlamaServer(
        int port,
        string modelPath,
        string? mmprojPath = null,
        int maxTokens = 256,
        string? grammar = null,
        string exePath = "llama-server",
        int? contextSize = null,
        int? gpuLayers = null)
    {
        var args = $"--host 127.0.0.1 --port {port} --model \"{modelPath}\"";
        if (mmprojPath is not null)
        {
            args += $" --mmproj \"{mmprojPath}\"";
        }

        if (maxTokens > 0)
        {
            args += $" --n-predict {maxTokens}";
        }

        if (grammar is not null)
        {
            args += $" --grammar-file \"{grammar}\"";
        }

        if (contextSize is > 0)
        {
            args += $" --ctx-size {contextSize}";
        }

        if (gpuLayers is not null)
        {
            args += $" --n-gpu-layers {gpuLayers}";
        }

        return new ModelServerSpec
        {
            ExePath = exePath,
            Arguments = args,
            Port = port,
            HealthPath = "/health"
        };
    }

    public static ModelServerSpec FromVlmProfile(
        VlmProfile profile,
        int port,
        string modelDir,
        string? exePath = null) =>
        ForLlamaServer(
            port,
            Path.Combine(modelDir, profile.Model),
            mmprojPath: string.IsNullOrEmpty(profile.Mmproj) ? null : Path.Combine(modelDir, profile.Mmproj),
            maxTokens: profile.MaxTokens,
            grammar: string.IsNullOrEmpty(profile.Grammar) ? null : Path.Combine(modelDir, profile.Grammar),
            exePath: LlamaServerLocator.Resolve(exePath ?? profile.Runtime));
}

public interface IModelServer : IDisposable
{
    ModelServerSpec Spec { get; }
    bool IsReady { get; }
    bool IsRunning { get; }
    ValueTask<bool> HealthAsync(CancellationToken ct = default);
    ValueTask<string> GenerateAsync(string endpoint, string requestJson, CancellationToken ct = default);
    ValueTask KillAsync();
}

public interface IModelRuntime : IDisposable
{
    bool IsAlive { get; }
    ValueTask<bool> HealthAsync(CancellationToken ct);
    ValueTask<string> GenerateAsync(string endpoint, string requestJson, CancellationToken ct);
    void Kill();
}

// 编排外部模型进程的生命周期：起进程→轮询health直到就绪/超时→派活→杀进程
// 模型(llama-server)绝不链入AOT二进制，始终作为兄弟进程跑，用完kill
public sealed class LocalModelServer : IModelServer
{
    private readonly Func<ModelServerSpec, IModelRuntime> _factory;
    private IModelRuntime? _runtime;
    private bool _disposed;

    public ModelServerSpec Spec { get; }
    public bool IsReady { get; private set; }
    public bool IsRunning => _runtime is not null && _runtime.IsAlive;

    private LocalModelServer(ModelServerSpec spec, Func<ModelServerSpec, IModelRuntime> factory)
    {
        Spec = spec;
        _factory = factory;
    }

    public static LocalModelServer Spawn(
        ModelServerSpec spec,
        Func<ModelServerSpec, IModelRuntime>? factory = null)
    {
        var server = new LocalModelServer(spec, factory ?? RealModelRuntime.Start);
        try
        {
            server.StartAsync().GetAwaiter().GetResult();
            return server;
        }
        catch
        {
            // 启动失败时进程可能已经spawn，必须回收，否则留孤儿进程
            server.Dispose();
            throw;
        }
    }

    private async Task StartAsync()
    {
        _runtime = _factory(Spec);
        using var cts = new CancellationTokenSource(Spec.StartupTimeoutMs);
        while (!cts.IsCancellationRequested)
        {
            if (!_runtime.IsAlive)
            {
                throw new ModelServerException($"{Spec.ExePath} exited before becoming ready");
            }

            bool ready = false;
            try
            {
                ready = await _runtime.HealthAsync(cts.Token);
            }
            catch
            {
                ready = false;
            }

            if (ready)
            {
                IsReady = true;
                return;
            }

            try
            {
                await Task.Delay(Spec.PollIntervalMs, cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        throw new ModelServerException($"{Spec.ExePath} not ready within {Spec.StartupTimeoutMs}ms");
    }

    public ValueTask<bool> HealthAsync(CancellationToken ct = default) =>
        _runtime!.HealthAsync(ct);

    public ValueTask<string> GenerateAsync(
        string endpoint,
        string requestJson,
        CancellationToken ct = default) =>
        _runtime!.GenerateAsync(endpoint, requestJson, ct);

    public ValueTask KillAsync()
    {
        Dispose();
        return default;
    }

    public void Dispose()
    {
        if (_disposed) { return; }
        _disposed = true;
        IsReady = false;
        if (_runtime is not null)
        {
            _runtime.Kill();
            _runtime.Dispose();
        }
    }
}

// 真实运行期seam：拉起llama-server进程+本地HTTP通信，骨架已就绪待接真权重
public sealed class RealModelRuntime : IModelRuntime
{
    private readonly Process _process;
    private readonly HttpClient _client;
    private readonly ModelServerSpec _spec;

    public bool IsAlive => !_process.HasExited;

    private RealModelRuntime(ModelServerSpec spec, Process process)
    {
        _spec = spec;
        _process = process;
        _client = new HttpClient
        {
            BaseAddress = new Uri(spec.BaseUrl),
            Timeout = TimeSpan.FromMilliseconds(spec.GenerateTimeoutMs)
        };
    }

    public static IModelRuntime Start(ModelServerSpec spec)
    {
        var psi = new ProcessStartInfo
        {
            FileName = spec.ExePath,
            Arguments = spec.Arguments,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        var process = Process.Start(psi)
            ?? throw new ModelServerException($"failed to start {spec.ExePath}");
        return new RealModelRuntime(spec, process);
    }

    public async ValueTask<bool> HealthAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await _client.GetAsync(_spec.HealthPath, ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask<string> GenerateAsync(
        string endpoint,
        string requestJson,
        CancellationToken ct)
    {
        using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
        using var resp = await _client.PostAsync(endpoint, content, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public void Kill()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                // 等进程真正退出再释放句柄，避免残留内核对象
                _process.WaitForExit(5000);
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        Kill();
        try
        {
            _process.Dispose();
        }
        catch
        {
        }

        _client.Dispose();
    }
}

// 无模型开发/测试用：永远健康、返回canned应答，让生命周期逻辑不依赖真权重
public sealed class StubModelRuntime : IModelRuntime
{
    private bool _alive = true;

    public StubModelRuntime(bool healthy = true, string canned = "{}")
    {
        Healthy = healthy;
        Canned = canned;
    }

    public bool Healthy { get; }
    public string Canned { get; }
    public bool IsAlive { get => _alive; set => _alive = value; }

    public ValueTask<bool> HealthAsync(CancellationToken ct) => new(Healthy && _alive);

    public ValueTask<string> GenerateAsync(string endpoint, string requestJson, CancellationToken ct) =>
        new(Canned);

    public void Kill() => _alive = false;

    public void Dispose() => _alive = false;
}
