using CanliSkor.Core.Caching;

namespace CanliSkor.Core.Services;

/// <summary>
/// What the provider lately didn't know or couldn't give. The next visitors are answered from here instead of asking
/// the same again: an id that doesn't exist, however often it is opened, and a page whose source is down, where each
/// request would first wait for its own timeouts. Never kept for long, and never used for live scores. Singleton.
/// </summary>
public sealed class ProviderMisses(TimeProvider timeProvider)
{
    /// <summary>Short, because the provider sometimes doesn't know for a moment what it knew before.</summary>
    public static readonly TimeSpan UnknownFor = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan RetryFailedAfter = TimeSpan.FromSeconds(20);

    private readonly ExpiringMap<string, Miss> _misses = new(capacity: 1_000, timeProvider);

    public bool IsUnknown(string key) => _misses.TryGet(key, out var miss) && miss == Miss.Unknown;

    public bool FailedLately(string key) => _misses.TryGet(key, out var miss) && miss == Miss.Failed;

    public void Unknown(string key) => _misses.Set(key, Miss.Unknown, UnknownFor);

    public void Failed(string key) => _misses.Set(key, Miss.Failed, RetryFailedAfter);

    private enum Miss
    {
        Unknown,
        Failed,
    }
}
