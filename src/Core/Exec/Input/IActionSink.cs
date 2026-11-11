using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Exec.Input;

// 动作出口契约：运行期把决策结果发往游戏（真实现走SendInput）
// 返回是否真的发出，节流层拦下的动作由调用方记进trace
public interface IActionSink
{
    bool Emit(ActionIntent action);

    // 包装层逐级转发
    bool Available { get; }

    // 空串表示没拒，trace靠它分清节流与没资格发
    string LastRefusal { get; }
}

// 只记录不真发，验证决策逻辑用
public sealed class RecordingActionSink : IActionSink
{
    private readonly List<ActionIntent> _recorded = [];

    public string Id => "recording";
    public bool Available => true;
    public string LastRefusal => "";

    public IReadOnlyList<ActionIntent> Recorded => _recorded;

    public bool Emit(ActionIntent action)
    {
        _recorded.Add(action);
        return true;
    }
}

// 出口节流，包住任意IActionSink：两击不短于key_interval，同一动作两次触发不短于该动作的cooldown抽取值
// 参数按verb取，未写的继承action层缺省，冷却写0即关闭，随机源由content_hash派生，同配置同序列必得同延迟序列
public sealed class ThrottledActionSink : IActionSink
{
    private readonly record struct VerbPolicy(int KeyIntervalMs, int CooldownMs, int CooldownJitterMs);

    private readonly IActionSink _inner;
    private readonly Func<long> _clock;
    private readonly Dictionary<string, VerbPolicy> _policies = new(StringComparer.Ordinal);
    private readonly VerbPolicy _fallback;
    private readonly Dictionary<string, long> _holdUntil = new(StringComparer.Ordinal);
    private long _lastKeyAt = long.MinValue / 2;
    private ulong _state;

    public ThrottledActionSink(IActionSink inner, ActionIr policy, ulong seed, Func<long>? clock = null)
    {
        _inner = inner;
        _clock = clock ?? (() => Environment.TickCount64);
        _fallback = new VerbPolicy(policy.KeyIntervalMs, policy.CooldownMs, policy.CooldownJitterMs);

        foreach (VerbDef verb in policy.Verbs)
        {
            // key_interval是物理下界，局部值只能收紧不能放宽
            int keyInterval = verb.KeyIntervalMs is int local
                ? Math.Max(policy.KeyIntervalMs, local)
                : policy.KeyIntervalMs;
            // 两个冷却字段任一非空即本动作独立，未写的那个按0算，写0即关闭
            bool ownCooldown = verb.CooldownMs.HasValue || verb.CooldownJitterMs.HasValue;
            int cooldownMin = ownCooldown ? verb.CooldownMs ?? 0 : policy.CooldownMs;
            int cooldownJitter = ownCooldown ? verb.CooldownJitterMs ?? 0 : policy.CooldownJitterMs;
            _policies[verb.Id] = new VerbPolicy(keyInterval, cooldownMin, Math.Max(0, cooldownJitter));
        }

        // xorshift状态不能全零，零种子换成固定奇数
        _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
    }

    public string Id => "throttled";
    public bool Available => _inner.Available;

    public int Accepted { get; private set; }
    public int Rejected { get; private set; }
    public string LastRefusal { get; private set; } = "";

    public bool Emit(ActionIntent action)
    {
        VerbPolicy policy = _policies.TryGetValue(action.Verb, out VerbPolicy found) ? found : _fallback;
        long now = _clock();

        if (now - _lastKeyAt < policy.KeyIntervalMs)
        {
            return Refuse(FailureCodes.Throttled);
        }

        if (_holdUntil.TryGetValue(action.Verb, out long until) && now < until)
        {
            return Refuse(FailureCodes.Throttled);
        }

        if (!_inner.Emit(action))
        {
            string innerReason = _inner.LastRefusal;
            return Refuse(innerReason.Length > 0 ? innerReason : FailureCodes.Throttled);
        }

        _lastKeyAt = now;
        _holdUntil[action.Verb] = now + policy.CooldownMs + SampleCooldown(policy.CooldownJitterMs);
        Accepted++;
        LastRefusal = "";
        return true;
    }

    private bool Refuse(string reason)
    {
        LastRefusal = reason;
        Rejected++;
        return false;
    }

    // 只在真正发出后抽取，被拦的触发不消耗随机数
    private int SampleCooldown(int jitterMs) => jitterMs == 0 ? 0 : (int)(Next() % (ulong)(jitterMs + 1));

    private ulong Next()
    {
        _state ^= _state >> 12;
        _state ^= _state << 25;
        _state ^= _state >> 27;
        return _state * 2685821657736338717UL;
    }
}
