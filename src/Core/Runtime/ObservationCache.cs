namespace AutoGameAssistant.Core.Runtime;

internal sealed class ObservationCache<T>
{
    private string _digest = "";
    private string _key = "";
    private long _timestamp;
    private T? _value;

    public bool TryGet(string digest, string key, long now, long ttlMs, out T? value)
    {
        value = default;
        if (_value is null || _digest != digest || _key != key || now - _timestamp >= ttlMs) { return false; }
        value = _value;
        return true;
    }

    public void Set(string digest, string key, long now, T value)
    {
        _digest = digest;
        _key = key;
        _timestamp = now;
        _value = value;
    }

    public void Invalidate() => _value = default;
}
