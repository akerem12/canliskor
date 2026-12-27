using System.Collections.Concurrent;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Polling;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// ESPN's days as they were last fetched. An Istanbul day is put together from two of ESPN's, so two days next to each
/// other have one in common: without this the poller asked for the whole of yesterday every five seconds to follow a
/// match of today, and whoever looked through the week had every day fetched twice. How long a day is good for depends
/// on what is on in it; one with a match in play is as good as not kept. Only in memory, and only so many.
/// </summary>
internal sealed class EspnDayCache(TimeProvider timeProvider)
{
    /// <summary>Two weeks of fourteen leagues are about 240.</summary>
    internal const int MaxDays = 400;

    /// <summary>
    /// Less than any poll waits, so no score is a poll late. Enough for two Istanbul days fetched in the same round to
    /// share the ESPN day they have in common.
    /// </summary>
    internal static readonly TimeSpan WhileActive = TimeSpan.FromSeconds(2);

    /// <summary>A result can still be corrected shortly after the whistle.</summary>
    internal static readonly TimeSpan JustFinished = TimeSpan.FromMinutes(1);

    /// <summary>Nothing on: only a match added or moved would make a difference. Shorter than the poller's longest pause.</summary>
    internal static readonly TimeSpan WhenQuiet = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan CorrectedWithin = TimeSpan.FromHours(4);

    /// <summary>More than the poller's lead before a kickoff: from here on it wants to see every change.</summary>
    private static readonly TimeSpan BeforeKickoff = TimeSpan.FromMinutes(10);

    private readonly ExpiringMap<(string LeagueCode, DateOnly EspnDate), LeagueScoreboard> _days = new(MaxDays, timeProvider);
    private readonly ConcurrentDictionary<(string LeagueCode, DateOnly EspnDate, bool IsLive), Lazy<Task<LeagueScoreboard>>> _loading = new();

    /// <param name="load">
    /// Gets no token of its own: several may be waiting for the answer, and one who leaves must not take it from the others.
    /// </param>
    public async Task<LeagueScoreboard> GetAsync(
        string leagueCode, DateOnly espnDate, Func<Task<LeagueScoreboard>> load, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_days.TryGet((leagueCode, espnDate), out var known))
        {
            return known;
        }

        // The live scores never wait for a visitor's request: it has another budget and may be turned away.
        var key = (leagueCode, espnDate, LiveWork.IsCurrent);
        var loading = _loading.GetOrAdd(key, _ => new Lazy<Task<LeagueScoreboard>>(LoadAsync));
        return await loading.Value.WaitAsync(cancellationToken);

        async Task<LeagueScoreboard> LoadAsync()
        {
            try
            {
                var day = await load();
                _days.Set((leagueCode, espnDate), day, KeepFor(day, timeProvider.GetUtcNow()));
                return day;
            }
            finally
            {
                _loading.TryRemove(key, out _);
            }
        }
    }

    internal static TimeSpan KeepFor(LeagueScoreboard day, DateTimeOffset now)
    {
        var keepFor = WhenQuiet;
        foreach (var match in day.Matches)
        {
            var wanted = PollingIntervalCalculator.IsActive(match, now) ? WhileActive
                : match.Status == MatchStatus.Scheduled && match.KickoffUtc > now ? match.KickoffUtc - BeforeKickoff - now
                : match.Status == MatchStatus.Finished && now - match.KickoffUtc < CorrectedWithin ? JustFinished
                : WhenQuiet;
            keepFor = wanted < keepFor ? wanted : keepFor;
        }

        return keepFor < WhileActive ? WhileActive : keepFor;
    }
}
