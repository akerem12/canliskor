using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Polling;

namespace CanliSkor.Core.Services;

/// <summary>
/// What the provider lately didn't know or couldn't give. The next visitors are answered from here instead of asking
/// the same again: an id that doesn't exist, however often it is opened, and a page whose source is down, where each
/// request would first wait for its own timeouts. Never kept for long. Live scores ask all the same, unless the provider
/// refused to answer. Singleton.
/// </summary>
public sealed class ProviderMisses(TimeProvider timeProvider)
{
    /// <summary>Short, because the provider sometimes doesn't know for a moment what it knew before.</summary>
    public static readonly TimeSpan UnknownFor = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan RetryFailedAfter = TimeSpan.FromSeconds(20);

    /// <summary>As long as the poller leaves a league alone that it was refused.</summary>
    public static readonly TimeSpan RetryRefusedAfter = TimeSpan.FromMinutes(1);

    /// <summary>
    /// A provider that hangs, or fails again and again, is only given up after half a minute. Nobody is kept waiting for
    /// that who can be shown what was known before.
    /// </summary>
    public static readonly TimeSpan PatienceWithCopy = TimeSpan.FromSeconds(4);

    private readonly ExpiringMap<string, Miss> _misses = new(capacity: 1_000, timeProvider);

    public bool IsUnknown(string key) => _misses.TryGet(key, out var miss) && miss == Miss.Unknown;

    public bool FailedLately(string key) => _misses.TryGet(key, out var miss) && miss is Miss.Failed or Miss.Refused;

    public bool RefusedLately(string key) => _misses.TryGet(key, out var miss) && miss == Miss.Refused;

    public void Unknown(string key) => _misses.Set(key, Miss.Unknown, UnknownFor);

    public void Failed(string key, FootballDataProviderException? reason = null)
    {
        var isRefusal = reason?.IsRefusal == true;
        _misses.Set(key, isRefusal ? Miss.Refused : Miss.Failed, isRefusal ? RetryRefusedAfter : RetryFailedAfter);
    }

    /// <summary>What <paramref name="load"/> gives, or the copy there is if that takes too long. Live scores wait.</summary>
    /// <param name="copy">Out of date, but better than nothing; null if there is nothing.</param>
    public async Task<T?> LoadOrCopyAsync<T>(string key, T? copy, Func<CancellationToken, Task<T?>> load, CancellationToken cancellationToken)
        where T : class
    {
        if (copy is null || LiveWork.IsCurrent)
        {
            return await load(cancellationToken);
        }

        using var patience = new CancellationTokenSource(PatienceWithCopy, timeProvider);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, patience.Token);
        try
        {
            return await load(either.Token);
        }
        catch (Exception) when (patience.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            Failed(key);
            return copy;
        }
    }

    private enum Miss
    {
        Unknown,
        Failed,
        Refused,
    }
}
