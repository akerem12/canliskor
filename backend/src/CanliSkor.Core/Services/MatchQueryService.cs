using System.Globalization;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Services;

/// <summary>
/// Read side for the API. Today and live data come only from the store, which the poller keeps current,
/// so that traffic never reaches the external API. Other days go through <see cref="OnDemandScoreboardLoader"/>.
/// </summary>
public sealed class MatchQueryService(
    IMatchStore store,
    OnDemandScoreboardLoader loader,
    PollSchedule schedule,
    IOptionsMonitor<FootballOptions> footballOptions,
    TimeProvider timeProvider)
{
    /// <summary>How far from today clients may browse. Bounds what browsing can ask of the provider.</summary>
    public const int MaxDaysAway = 7;

    public bool IsBrowsable(DateOnly date) =>
        Math.Abs(date.DayNumber - IstanbulTime.Today(timeProvider).DayNumber) <= MaxDaysAway;

    /// <summary>One day's scoreboards, and whether that is all of them.</summary>
    /// <param name="date">An Istanbul date within <see cref="MaxDaysAway"/> of today; null means today.</param>
    public async Task<MatchDay> GetDayAsync(DateOnly? date = null, CancellationToken cancellationToken = default)
    {
        var today = IstanbulTime.Today(timeProvider);
        var day = date ?? today;
        if (!IsBrowsable(day))
        {
            throw new ArgumentOutOfRangeException(nameof(date), day, $"Only dates within {MaxDaysAway} days of today are available.");
        }

        // Other days all leagues at once; the gate keeps it to a few provider calls at a time.
        var leagues = footballOptions.CurrentValue.Leagues;
        var snapshots = await Task.WhenAll(leagues.Select(leagueCode => day == today
            ? store.GetAsync(leagueCode, day, cancellationToken)
            : loader.GetAsync(leagueCode, day, today, cancellationToken)));

        var missing = leagues.Where((_, i) => snapshots[i] is null).ToList();
        var completeness = missing.Count == 0 ? DayCompleteness.Complete
            // Today's come from the poller, which hasn't got to these yet. Everything else was asked for, in vain.
            : day == today && missing.Any(leagueCode => schedule.DueAt(leagueCode, day) is null) ? DayCompleteness.Loading
            : DayCompleteness.Partial;

        return new MatchDay(
            day, [.. snapshots.OfType<ScoreboardSnapshot>().Where(s => s.Scoreboard.Matches.Count > 0)], completeness, missing, Version(snapshots, completeness));
    }

    /// <summary>A scoreboard only changes by being fetched again, so the times they were fetched at say it all.</summary>
    private static string Version(IEnumerable<ScoreboardSnapshot?> snapshots, DayCompleteness completeness)
    {
        var version = (ulong)completeness;
        foreach (var snapshot in snapshots)
        {
            version = unchecked((version * 1_000_003) ^ (ulong)(snapshot?.FetchedAtUtc.UtcTicks ?? 0));
        }

        return version.ToString("x", CultureInfo.InvariantCulture);
    }

    /// <summary>In-play matches only. Includes yesterday so games running past midnight still show.</summary>
    public async Task<IReadOnlyList<ScoreboardSnapshot>> GetLiveAsync(CancellationToken cancellationToken = default)
    {
        var today = IstanbulTime.Today(timeProvider);
        var yesterday = today.AddDays(-1);
        var result = new List<ScoreboardSnapshot>();

        foreach (var leagueCode in footballOptions.CurrentValue.Leagues)
        {
            var prev = await store.GetAsync(leagueCode, yesterday, cancellationToken);
            var curr = await store.GetAsync(leagueCode, today, cancellationToken);

            var matches = (prev?.Scoreboard.Matches ?? [])
                .Concat(curr?.Scoreboard.Matches ?? [])
                .Where(m => m.Status.IsInPlay())
                .DistinctBy(m => m.Id)
                .OrderBy(m => m.KickoffUtc)
                .ToList();

            if (matches.Count == 0)
            {
                continue;
            }

            var latest = curr is not null && (prev is null || curr.FetchedAtUtc >= prev.FetchedAtUtc) ? curr : prev!;
            result.Add(latest with { Scoreboard = latest.Scoreboard with { Matches = matches } });
        }

        return result;
    }
}
