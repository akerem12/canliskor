using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Services;

/// <summary>
/// Match details (events, statistics), loaded on request and cached in the store. How long a cached detail is
/// good for depends on the match: one poll interval while it is live, so any number of viewers cost one provider
/// call per interval; longer before kickoff and after full time. A cached detail is also stale as soon as the
/// poller's scoreboard shows a different score or status for the match, so a pushed goal is followed by a detail
/// that has the scorer. Shares <see cref="OnDemandFetchGate"/> with
/// browsing, so all request-driven provider calls together stay within its limit.
/// </summary>
public sealed partial class MatchDetailService(
    IFootballDataProvider provider,
    IMatchStore store,
    OnDemandFetchGate gate,
    ProviderMisses misses,
    IOptionsMonitor<FootballOptions> footballOptions,
    IOptionsMonitor<PollingOptions> pollingOptions,
    TimeProvider timeProvider,
    ILogger<MatchDetailService> logger)
{
    /// <summary>Kickoff times and line-ups can still change, but nothing happens on the pitch.</summary>
    public static readonly TimeSpan ScheduledRefreshAfter = TimeSpan.FromMinutes(30);

    /// <summary>Results are settled; this only picks up late corrections (e.g. a goal credited to another player).</summary>
    public static readonly TimeSpan FinalRefreshAfter = TimeSpan.FromHours(6);

    /// <summary>Until a match has settled (<see cref="PlayerRatings.SettledAfter"/>) such corrections are to be expected.</summary>
    public static readonly TimeSpan SettlingRefreshAfter = TimeSpan.FromMinutes(10);

    /// <summary>How long a detail is good for in any case, unless the scoreboard has shown something newer since.</summary>
    public static readonly TimeSpan MinRefreshInterval = TimeSpan.FromSeconds(5);

    /// <returns>
    /// The cached or freshly loaded detail; the stale one if loading fails; null if the league isn't followed
    /// or the provider doesn't know the match.
    /// </returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public Task<MatchDetailSnapshot?> GetAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default) =>
        LoadAsync(leagueCode, matchId, refresh: false, cancellationToken);

    /// <summary>
    /// Like <see cref="GetAsync"/>, but loads a new detail even if the cached one is still good, unless that one
    /// has just been loaded. For the poller, which keeps watched live matches current.
    /// </summary>
    public Task<MatchDetailSnapshot?> RefreshAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default) =>
        LoadAsync(leagueCode, matchId, refresh: true, cancellationToken);

    private async Task<MatchDetailSnapshot?> LoadAsync(string leagueCode, string matchId, bool refresh, CancellationToken cancellationToken)
    {
        // Only followed leagues: requests can't make us fetch anything else from the provider.
        if (!footballOptions.CurrentValue.Leagues.Contains(leagueCode))
        {
            return null;
        }

        var cached = await store.GetDetailAsync(leagueCode, matchId, cancellationToken);
        if (cached is not null && await IsFreshAsync(cached, refresh, cancellationToken))
        {
            return cached;
        }

        var key = $"detail:{leagueCode}:{matchId}";
        return await misses.LoadOrCopyAsync(key, cached, ct => LoadAsync(key, leagueCode, matchId, refresh, ct), cancellationToken);
    }

    private async Task<MatchDetailSnapshot?> LoadAsync(
        string key, string leagueCode, string matchId, bool refresh, CancellationToken cancellationToken)
    {
        using (await gate.AcquireKeyAsync(key, cancellationToken))
        {
            // Another request for this match may have loaded it while we waited (typical for a live match with many viewers).
            var cached = await store.GetDetailAsync(leagueCode, matchId, cancellationToken);
            if (cached is not null && await IsFreshAsync(cached, refresh, cancellationToken))
            {
                return cached;
            }

            if (!LiveWork.IsCurrent && misses.IsUnknown(key))
            {
                return null;
            }

            // Live scores and notifications try every time: a goal mustn't wait because the last look failed. Only a
            // provider that refuses to answer is left alone by them as well.
            if (LiveWork.IsCurrent ? misses.RefusedLately(key) : misses.FailedLately(key))
            {
                return cached ?? throw new FootballDataProviderException($"Loading {key} failed a moment ago.");
            }

            using (await gate.AcquireAsync(cancellationToken))
            {
                try
                {
                    var detail = await provider.GetMatchDetailAsync(leagueCode, matchId, cancellationToken);
                    if (detail is null)
                    {
                        misses.Unknown(key);
                        return null;
                    }

                    var snapshot = new MatchDetailSnapshot(AssistAttribution.Apply(PlayingTime.Apply(detail)), timeProvider.GetUtcNow());
                    await store.SetDetailAsync(snapshot, cancellationToken);
                    return snapshot;
                }
                catch (FootballDataProviderException ex)
                {
                    misses.Failed(key, ex);
                    if (cached is null)
                    {
                        throw;
                    }

                    LogLoadFailed(ex, leagueCode, matchId);
                    return cached;
                }
            }
        }
    }

    private async Task<bool> IsFreshAsync(MatchDetailSnapshot snapshot, bool refresh, CancellationToken cancellationToken)
    {
        var match = snapshot.Detail.Match;
        var now = timeProvider.GetUtcNow();
        var age = now - snapshot.FetchedAtUtc;
        if (await ScoreboardIsAheadAsync(match, snapshot.FetchedAtUtc, cancellationToken))
        {
            return false;
        }

        if (refresh)
        {
            // The poller's rounds are a few tenths of a second more or less than the interval apart: held to all of it,
            // every other round would find the detail too young.
            return age < MinRefreshInterval - ScoreboardPoller.DueSlack;
        }

        var maxAge = match.Status switch
        {
            MatchStatus.Finished when snapshot.FetchedAtUtc - match.KickoffUtc < PlayerRatings.SettledAfter => SettlingRefreshAfter,
            MatchStatus.Finished or MatchStatus.Postponed or MatchStatus.Cancelled => FinalRefreshAfter,
            // Also covers a match past kickoff that isn't flagged live yet.
            _ when PollingIntervalCalculator.IsActive(match, now) => pollingOptions.CurrentValue.LiveInterval,
            _ => ScheduledRefreshAfter,
        };

        return age < maxAge;
    }

    /// <summary>
    /// True if a scoreboard fetched after the detail shows a different score or status: the goal can't be in the detail,
    /// however young that is. ESPN's summary can lag its scoreboard by a few seconds. That doesn't make every request
    /// ask again: a detail loaded since is newer than the scoreboard, until the poller has fetched the next one.
    /// </summary>
    private async Task<bool> ScoreboardIsAheadAsync(Match match, DateTimeOffset detailFetchedAtUtc, CancellationToken cancellationToken)
    {
        var scoreboard = await store.GetAsync(match.LeagueCode, IstanbulTime.DateOf(match.KickoffUtc), cancellationToken);
        var current = scoreboard?.Scoreboard.Matches.FirstOrDefault(m => m.Id == match.Id);

        return current is not null
            && scoreboard!.FetchedAtUtc > detailFetchedAtUtc
            && (current.Score != match.Score || current.Status != match.Status);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading match {MatchId} ({LeagueCode}) failed; serving the cached copy")]
    private partial void LogLoadFailed(Exception exception, string leagueCode, string matchId);
}
