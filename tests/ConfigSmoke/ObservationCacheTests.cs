using AutoGameAssistant.Core.Runtime;

namespace AutoGameAssistant.Tests;

public class ObservationCacheTests
{
    [Fact]
    public void TryGet_SameDigestAndKey_ReturnsCachedValue()
    {
        var cache = new ObservationCache<string>();
        cache.Set("abc", "simd|zh", 1000, "cached");

        Assert.True(cache.TryGet("abc", "simd|zh", 1200, 750, out string? value));
        Assert.Equal("cached", value);
    }

    [Fact]
    public void TryGet_DigestChanged_ReturnsFalse()
    {
        var cache = new ObservationCache<string>();
        cache.Set("abc", "simd|zh", 1000, "cached");

        Assert.False(cache.TryGet("def", "simd|zh", 1200, 750, out _));
    }

    [Fact]
    public void TryGet_KeyChanged_ReturnsFalse()
    {
        var cache = new ObservationCache<string>();
        cache.Set("abc", "simd|zh", 1000, "cached");

        Assert.False(cache.TryGet("abc", "winocr|zh", 1200, 750, out _));
    }

    [Fact]
    public void TryGet_Expired_ReturnsFalse()
    {
        var cache = new ObservationCache<string>();
        cache.Set("abc", "simd|zh", 1000, "cached");

        Assert.False(cache.TryGet("abc", "simd|zh", 1750, 750, out _));
    }

    [Fact]
    public void Invalidate_DropsCachedValue()
    {
        var cache = new ObservationCache<string>();
        cache.Set("abc", "simd|zh", 1000, "cached");
        cache.Invalidate();

        Assert.False(cache.TryGet("abc", "simd|zh", 1200, 750, out _));
    }
}
