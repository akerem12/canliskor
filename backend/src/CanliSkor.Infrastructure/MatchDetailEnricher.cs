using System.Collections.Concurrent;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure;

/// <summary>What was found for one match. Players are known by their id.</summary>
/// <param name="Stats">Only the detailed (nullable) numbers are used; goals, cards and the like come from the match itself.</param>
internal sealed record MatchExtras(
    IReadOnlyDictionary<string, string> Photos,
    IReadOnlyDictionary<string, PlayerMatchStats> Stats,
    CoachInfo? HomeCoach,
    CoachInfo? AwayCoach);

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

    /// <summary>After a load that failed or brought no statistics.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);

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
        if (!IsFresh(known, detail.Match.Status))
        {
            var load = StartLoad(detail);

            // Old numbers do for a match in play, where new ones follow soon. Those of a match that has ended since don't.
            if (known is null || (!detail.Match.Status.IsInPlay() && known.Phase != PhaseOf(detail.Match.Status)))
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
        if (!IsFresh(known, detail.Match.Status))
        {
            _ = StartLoad(detail);
        }

        return Add(detail, known?.Extras);
    }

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
                var before = Known(detail)?.Extras ?? Nothing;
                var extras = before;
                var complete = false;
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
                    complete = detail.Match.Status == MatchStatus.Scheduled || loaded.Stats.Count > 0;
                }
                catch (Exception ex) when (!_stopping.IsCancellationRequested)
                {
                    LogLoadFailed(ex, detail.Match.Id);
                }

                cache.Set(key, new Entry(extras, PhaseOf(detail.Match.Status), complete, timeProvider.GetUtcNow()), new MemoryCacheEntryOptions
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

    private bool IsFresh(Entry? entry, MatchStatus status)
    {
        var phase = PhaseOf(status);
        if (entry is null || entry.Phase != phase)
        {
            return false;
        }

        var refreshAfter = phase switch
        {
            _ when !entry.Complete => RetryAfter,
            Phase.Before => ScheduledRefreshAfter,
            Phase.InPlay => LiveRefreshAfter,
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
            Stats = extras.Stats.TryGetValue(player.Id, out var detailed) ? WithCounts(detailed, player.Stats) : player.Stats,
        };

        TeamLineup AddToTeam(TeamLineup lineup, CoachInfo? coach) => lineup with
        {
            Coach = coach ?? lineup.Coach,
            Rows = [.. lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)[.. row.Select(AddTo)])],
            Bench = [.. lineup.Bench.Select(AddTo)],
        };

        return detail with { Lineups = new MatchLineups(AddToTeam(lineups.Home, extras.HomeCoach), AddToTeam(lineups.Away, extras.AwayCoach)) };
    }

    /// <summary>The detailed numbers with the match's own counts, which are newer.</summary>
    private static PlayerMatchStats WithCounts(PlayerMatchStats detailed, PlayerMatchStats counts) => detailed with
    {
        Goals = counts.Goals,
        Assists = counts.Assists,
        Shots = counts.Shots,
        ShotsOnTarget = counts.ShotsOnTarget,
        FoulsCommitted = counts.FoulsCommitted,
        FoulsSuffered = counts.FoulsSuffered,
        Offsides = counts.Offsides,
        YellowCards = counts.YellowCards,
        RedCards = counts.RedCards,
        OwnGoals = counts.OwnGoals,
        Saves = counts.Saves,
        GoalsConceded = counts.GoalsConceded,
    };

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

    private sealed record Entry(MatchExtras Extras, Phase Phase, bool Complete, DateTimeOffset LoadedAt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading photos and player statistics of match {MatchId} failed; the page goes without")]
    private partial void LogLoadFailed(Exception exception, string matchId);
}
