using System.Globalization;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Caching.Memory;

namespace CanliSkor.Infrastructure.Caching;

/// <summary>
/// IMemoryCache-backed store. Snapshots are immutable records, so readers can safely share them
/// while the poller replaces entries — no locking needed.
/// </summary>
internal sealed class InMemoryMatchStore(IMemoryCache cache) : IMatchStore
{
    /// <summary>
    /// Upper bound on cached items so scans over arbitrary match or player ids cannot exhaust memory
    /// on small containers. Scoreboards keep high priority; details and profiles are evicted first.
    /// </summary>
    internal const long CacheSizeLimit = 2_000;

    // Old days fall out on their own; we only ever need today and yesterday.
    private static readonly TimeSpan Retention = TimeSpan.FromDays(2);

    // Details and squads are only kept for repeat views; their services decide when one is stale.
    private static readonly TimeSpan DetailRetention = TimeSpan.FromDays(1);
    private static readonly TimeSpan DetailSlidingExpiration = TimeSpan.FromHours(6);

    public Task<ScoreboardSnapshot?> GetAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default) =>
        Task.FromResult(cache.Get<ScoreboardSnapshot>(Key(leagueCode, date)));

    public Task SetAsync(ScoreboardSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        cache.Set(Key(snapshot.Scoreboard.League.Code, snapshot.Scoreboard.Date), snapshot, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = Retention,
            Priority = CacheItemPriority.High,
            Size = 2,
        });
        return Task.CompletedTask;
    }

    public Task<MatchDetailSnapshot?> GetDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default) =>
        Task.FromResult(cache.Get<MatchDetailSnapshot>(DetailKey(leagueCode, matchId)));

    public Task SetDetailAsync(MatchDetailSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var match = snapshot.Detail.Match;
        cache.Set(DetailKey(match.LeagueCode, match.Id), snapshot, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = DetailRetention,
            SlidingExpiration = DetailSlidingExpiration,
            Priority = CacheItemPriority.Normal,
            Size = 2,
        });
        return Task.CompletedTask;
    }

    public Task<SquadSnapshot?> GetSquadAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default) =>
        Task.FromResult(cache.Get<SquadSnapshot>(SquadKey(leagueCode, teamId)));

    public Task SetSquadAsync(SquadSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        cache.Set(SquadKey(snapshot.Squad.LeagueCode, snapshot.Squad.TeamId), snapshot, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = DetailRetention,
            SlidingExpiration = DetailSlidingExpiration,
            Priority = CacheItemPriority.Low,
            Size = 1,
        });
        return Task.CompletedTask;
    }

    public Task<Timestamped<T>?> GetCachedAsync<T>(string key, CancellationToken cancellationToken = default)
        where T : class =>
        Task.FromResult(cache.Get<Timestamped<T>>($"cached:{key}"));

    public Task SetCachedAsync<T>(string key, Timestamped<T> entry, CancellationToken cancellationToken = default)
        where T : class
    {
        cache.Set($"cached:{key}", entry, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = DetailRetention,
            SlidingExpiration = DetailSlidingExpiration,
            Priority = CacheItemPriority.Low,
            Size = 2,
        });
        return Task.CompletedTask;
    }

    private static string DetailKey(string leagueCode, string matchId) => $"detail:{leagueCode}:{matchId}";

    private static string SquadKey(string leagueCode, string teamId) => $"squad:{leagueCode}:{teamId}";

    private static string Key(string leagueCode, DateOnly date) =>
        $"scoreboard:{leagueCode}:{date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";
}
