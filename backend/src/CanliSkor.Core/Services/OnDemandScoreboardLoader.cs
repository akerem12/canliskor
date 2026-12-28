using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Polling;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Core.Services;

/// <summary>
/// Loads scoreboards for dates the poller doesn't cover (browsing other days), caching them in the same store.
/// The only path where a client request can reach the provider, so it is deliberately conservative:
/// finished days are fetched once, fixture lists at most every <see cref="RefreshAfter"/>,
/// and only a few fetches run at a time across the whole app (<see cref="OnDemandFetchGate"/>).
/// </summary>
public sealed partial class OnDemandScoreboardLoader(
    IFootballDataProvider provider,
    IMatchStore store,
    OnDemandFetchGate gate,
    ProviderMisses misses,
    TimeProvider timeProvider,
    ILogger<OnDemandScoreboardLoader> logger)
{
    /// <summary>Fixtures (kickoff times, postponements) can still change; results of finished days can't.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(30);

    /// <returns>The cached or freshly loaded snapshot; the stale one if loading fails; null if there is nothing.</returns>
    public async Task<ScoreboardSnapshot?> GetAsync(string leagueCode, DateOnly date, DateOnly today, CancellationToken cancellationToken = default)
    {
        var cached = await store.GetAsync(leagueCode, date, cancellationToken);
        if (cached is not null && IsFresh(cached, today))
        {
            return cached;
        }

        var key = $"scoreboard:{leagueCode}:{date:yyyyMMdd}";
        return await misses.LoadOrCopyAsync(key, cached, ct => LoadAsync(key, leagueCode, date, today, ct), cancellationToken);
    }

    private async Task<ScoreboardSnapshot?> LoadAsync(
        string key, string leagueCode, DateOnly date, DateOnly today, CancellationToken cancellationToken)
    {
        using (await gate.AcquireKeyAsync(key, cancellationToken))
        {
            // Another request for this scoreboard may have loaded it while we waited.
            var cached = await store.GetAsync(leagueCode, date, cancellationToken);
            if (cached is not null && IsFresh(cached, today))
            {
                return cached;
            }

            if (misses.FailedLately(key))
            {
                return cached;
            }

            using (await gate.AcquireAsync(cancellationToken))
            {
                try
                {
                    var scoreboard = await provider.GetScoreboardAsync(leagueCode, date, cancellationToken);
                    var snapshot = new ScoreboardSnapshot(scoreboard, timeProvider.GetUtcNow());
                    await store.SetAsync(snapshot, cancellationToken);
                    return snapshot;
                }
                catch (FootballDataProviderException ex)
                {
                    misses.Failed(key, ex);
                    LogLoadFailed(ex, leagueCode, date);
                    return cached;
                }
            }
        }
    }

    private bool IsFresh(ScoreboardSnapshot snapshot, DateOnly today)
    {
        var matches = snapshot.Scoreboard.Matches;
        var final = matches.All(m => m.Status is MatchStatus.Finished or MatchStatus.Postponed or MatchStatus.Cancelled);

        // A past day whose matches are all over never changes again (also true for a past day without matches).
        // Anything else may still change — but a live game on yesterday's board is kept fresh by the poller.
        if (final && snapshot.Scoreboard.Date < today)
        {
            return true;
        }

        var now = timeProvider.GetUtcNow();
        return now - snapshot.FetchedAtUtc < RefreshAfter || matches.Any(m => PollingIntervalCalculator.IsActive(m, now));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "On-demand load of {LeagueCode} for {Date} failed")]
    private partial void LogLoadFailed(Exception exception, string leagueCode, DateOnly date);
}

/// <summary>
/// App-wide limit of <see cref="MaxConcurrentFetches"/> on-demand provider calls at a time. Enough to load a
/// day's leagues side by side (one after another took 3-4 seconds), few enough not to burst requests at an
/// unofficial API. Singleton; the services that use it are scoped.
/// </summary>
public sealed class OnDemandFetchGate : IDisposable
{
    public const int MaxConcurrentFetches = 6;

    private readonly SemaphoreSlim _semaphore = new(MaxConcurrentFetches, MaxConcurrentFetches);
    private readonly Lock _keysLock = new();
    private readonly Dictionary<string, KeyedGate> _keys = new(StringComparer.Ordinal);

    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);
        return new Releaser(_semaphore);
    }

    /// <summary>
    /// Serializes concurrent cache misses for the same resource key so a burst of identical requests triggers one
    /// provider call instead of <see cref="MaxConcurrentFetches"/> duplicate ones, while distinct keys still run
    /// concurrently up to the app-wide limit.
    /// </summary>
    public async Task<IDisposable> AcquireKeyAsync(string key, CancellationToken cancellationToken)
    {
        KeyedGate keyed;
        lock (_keysLock)
        {
            if (!_keys.TryGetValue(key, out keyed!))
            {
                keyed = new KeyedGate();
                _keys[key] = keyed;
            }

            keyed.Users++;
        }

        try
        {
            await keyed.Semaphore.WaitAsync(cancellationToken);
            return new KeyedReleaser(this, key, keyed);
        }
        catch
        {
            ReleaseKey(key, keyed, releaseSemaphore: false);
            throw;
        }
    }

    private void ReleaseKey(string key, KeyedGate keyed, bool releaseSemaphore)
    {
        if (releaseSemaphore)
        {
            keyed.Semaphore.Release();
        }

        var dispose = false;
        lock (_keysLock)
        {
            if (--keyed.Users == 0)
            {
                _keys.Remove(key);
                dispose = true;
            }
        }

        if (dispose)
        {
            keyed.Semaphore.Dispose();
        }
    }

    public void Dispose() => _semaphore.Dispose();

    private sealed class KeyedGate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users;
    }

    private sealed class KeyedReleaser(OnDemandFetchGate owner, string key, KeyedGate keyed) : IDisposable
    {
        public void Dispose() => owner.ReleaseKey(key, keyed, releaseSemaphore: true);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }
}
