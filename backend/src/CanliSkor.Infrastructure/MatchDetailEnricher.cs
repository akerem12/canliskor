using System.Collections.Concurrent;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure;

/// <summary>What was found for one match. Players are known by their id.</summary>
/// <param name="Stats">Only the detailed (nullable) numbers are used; goals, cards and the like come from the match itself.</param>
/// <param name="IsPostponed">Whether <paramref name="Stats"/> are missing because the server has asked enough for this minute.</param>
internal sealed record MatchExtras(
    IReadOnlyDictionary<string, string> Photos,
    IReadOnlyDictionary<string, PlayerMatchStats> Stats,
    CoachInfo? HomeCoach,
    CoachInfo? AwayCoach,
    bool IsPostponed = false);

internal interface IMatchExtrasLoader
{
    Task<MatchExtras> LoadAsync(MatchDetail detail, CancellationToken cancellationToken);
}

/// <summary>
/// Keeps each match's <see cref="MatchExtras"/> and loads them in the background, once at a time per match and for a
/// few matches at a time, however many people are looking.
/// </summary>
internal sealed partial class MatchDetailEnricher(
    IMatchExtrasLoader loader,
    IMemoryCache cache,
    TimeProvider timeProvider,
    ILogger<MatchDetailEnricher> logger) : IMatchDetailEnricher, IDisposable
{
    /// <summary>Detailed statistics of a match in play may be this old: they cost a request per player.</summary>
    public static readonly TimeSpan LiveRefreshAfter = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan ScheduledRefreshAfter = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan FinalRefreshAfter = TimeSpan.FromHours(6);

    /// <summary>In the first hour after a match numbers are still being corrected; the rating made of them is final only then.</summary>
    public static readonly TimeSpan SettlingRefreshAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// After a load that failed or left out some of the players' statistics. Twice as long after each further one: some
    /// matches never have them.
    /// </summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);

    /// <summary>After a load for which this minute had no room. That is no failure, and says nothing about the match.</summary>
    public static readonly TimeSpan PostponedFor = TimeSpan.FromSeconds(10);

    /// <summary>So many of those who played have to have their statistics.</summary>
    private const double LeastCoverage = 0.9;

    /// <summary>After so many loads in vain nobody is told to wait any more.</summary>
    private const int MostTries = 3;

    /// <summary>How long opening a page waits. What comes later is there for the next request or live push.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    private const int MaxConcurrentLoads = 3;

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);
    private static readonly MatchExtras Nothing = new(new Dictionary<string, string>(), new Dictionary<string, PlayerMatchStats>(), null, null);

    private readonly SemaphoreSlim _loads = new(MaxConcurrentLoads, MaxConcurrentLoads);
    private readonly ConcurrentDictionary<string, Lazy<Task>> _loading = new();
    private readonly CancellationTokenSource _stopping = new();

    public async Task<MatchDetail> EnrichAsync(MatchDetail detail, CancellationToken cancellationToken = default)
    {
        if (detail.Lineups is null)
        {
            return detail;
        }

        var known = Known(detail);
        if (!IsFresh(known, detail.Match))
        {
            var load = StartLoad(detail);

            // Old numbers do for a match in play, where new ones follow soon. Those of a match that has ended since don't.
            if (known is null || known.IsPostponed || (!detail.Match.Status.IsInPlay() && known.Phase != PhaseOf(detail.Match.Status)))
            {
                try
                {
                    await load.WaitAsync(MaxWait, timeProvider, cancellationToken);
                }
                catch (TimeoutException)
                {
                    // It goes on loading; the page does without for now.
                }
            }
        }

        return Add(detail, Known(detail)?.Extras);
    }

    public MatchDetail AddKnown(MatchDetail detail)
    {
        if (detail.Lineups is null)
        {
            return detail;
        }

        var known = Known(detail);
        if (!IsFresh(known, detail.Match))
        {
            _ = StartLoad(detail);
        }

        return Add(detail, known?.Extras);
    }

    public bool IsLoading(MatchDetail detail) =>
        detail.Lineups is not null && (Known(detail) is not { } known || known.IsPostponed || (known.Failures is > 0 and < MostTries));

    /// <summary>The returned task never fails.</summary>
    private Task StartLoad(MatchDetail detail)
    {
        var key = Key(detail);
        return _loading.GetOrAdd(key, _ => new Lazy<Task>(() => Task.Run(() => LoadAsync(key, detail)))).Value;
    }

    private async Task LoadAsync(string key, MatchDetail detail)
    {
        try
        {
            await _loads.WaitAsync(_stopping.Token);
            try
            {
                var known = Known(detail);
                var before = known?.Extras ?? Nothing;
                var extras = before;
                var complete = false;
                var postponed = false;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                    timeout.CancelAfter(LoadTimeout);
                    var loaded = await loader.LoadAsync(detail, timeout.Token);

                    // What one site failed to give this time is kept from the last.
                    extras = new MatchExtras(
                        Merge(before.Photos, loaded.Photos),
                        Merge(before.Stats, loaded.Stats),
                        loaded.HomeCoach ?? before.HomeCoach,
                        loaded.AwayCoach ?? before.AwayCoach);
                    postponed = loaded.IsPostponed;
                    complete = detail.Match.Status == MatchStatus.Scheduled
                        || (loaded.Stats.Count > 0 && loaded.Stats.Count >= detail.Lineups!.All().Count(player => player.MinutesPlayed is not null) * LeastCoverage);
                }
                catch (Exception ex) when (!_stopping.IsCancellationRequested)
                {
                    LogLoadFailed(ex, detail.Match.Id);
                }

                var phase = PhaseOf(detail.Match.Status);
                var failures = complete ? 0 : (known?.Phase == phase ? known.Failures : 0) + (postponed ? 0 : 1);
                cache.Set(key, new Entry(extras, phase, failures, timeProvider.GetUtcNow(), postponed), new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1),
                    Size = 2,
                });
            }
            finally
            {
                _loads.Release();
            }
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            // The app is stopping.
        }
        finally
        {
            _loading.TryRemove(key, out _);
        }
    }

    private Entry? Known(MatchDetail detail) => cache.Get<Entry>(Key(detail));

    private bool IsFresh(Entry? entry, Match match)
    {
        var phase = PhaseOf(match.Status);
        if (entry is null || entry.Phase != phase)
        {
            return false;
        }

        var refreshAfter = phase switch
        {
            _ when entry.IsPostponed => PostponedFor,
            // In play they may begin to come any time.
            _ when entry.Failures > 0 => RetryAfter * Math.Pow(2, Math.Min(entry.Failures - 1, phase == Phase.InPlay ? 2 : 6)),
            Phase.Before => ScheduledRefreshAfter,
            Phase.InPlay => LiveRefreshAfter,
            _ when entry.LoadedAt - match.KickoffUtc < PlayerRatings.SettledAfter => SettlingRefreshAfter,
            _ => FinalRefreshAfter,
        };
        return timeProvider.GetUtcNow() - entry.LoadedAt < refreshAfter;
    }

    private static MatchDetail Add(MatchDetail detail, MatchExtras? extras)
    {
        if (extras is null || detail.Lineups is not { } lineups)
        {
            return detail;
        }

        LineupPlayer AddTo(LineupPlayer player) => player with
        {
            PhotoUrl = extras.Photos.GetValueOrDefault(player.Id) ?? player.PhotoUrl,
            Stats = extras.Stats.TryGetValue(player.Id, out var detailed) ? detailed.WithCountsOf(player.Stats) : player.Stats,
        };

        TeamLineup AddToTeam(TeamLineup lineup, CoachInfo? coach) => lineup with
        {
            Coach = coach ?? lineup.Coach,
            Rows = [.. lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)[.. row.Select(AddTo)])],
            Bench = [.. lineup.Bench.Select(AddTo)],
        };

        return detail with { Lineups = new MatchLineups(AddToTeam(lineups.Home, extras.HomeCoach), AddToTeam(lineups.Away, extras.AwayCoach)) };
    }

    private static Dictionary<string, T> Merge<T>(IReadOnlyDictionary<string, T> before, IReadOnlyDictionary<string, T> loaded)
    {
        var merged = new Dictionary<string, T>(before, StringComparer.Ordinal);
        foreach (var (id, value) in loaded)
        {
            merged[id] = value;
        }

        return merged;
    }

    private static string Key(MatchDetail detail) => $"match-extras:{detail.Match.LeagueCode}:{detail.Match.Id}";

    private static Phase PhaseOf(MatchStatus status) =>
        status.IsInPlay() ? Phase.InPlay : status == MatchStatus.Scheduled ? Phase.Before : Phase.Over;

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private enum Phase
    {
        Before,
        InPlay,
        Over,
    }

    /// <param name="Failures">How many loads in a row were not complete, this one included.</param>
    private sealed record Entry(MatchExtras Extras, Phase Phase, int Failures, DateTimeOffset LoadedAt, bool IsPostponed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading photos and player statistics of match {MatchId} failed; the page goes without")]
    private partial void LogLoadFailed(Exception exception, string matchId);
}
