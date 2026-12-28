using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Polling;

/// <summary>
/// One polling round: fetch every followed league that is due, update the store, push what changed, refresh the
/// details of watched live matches, and decide when to poll next. A league is due every few seconds while it has
/// a match in play or about to kick off, and rarely otherwise, so quiet leagues cost next to nothing.
/// A few leagues are fetched side by side, and a slow one is not waited for: its answer is taken in whenever it
/// comes, while the next rounds go on without it. The same league is never fetched twice at once.
/// Kept separate from the hosted service so it can be unit-tested without timers or a host.
/// </summary>
public sealed partial class ScoreboardPoller(
    IFootballDataProvider provider,
    IMatchStore store,
    IMatchUpdatePublisher publisher,
    LiveDetailRefresher detailRefresher,
    PollSchedule schedule,
    NotificationSignal notificationSignal,
    ObservedTimelines observedTimelines,
    IOptionsMonitor<FootballOptions> footballOptions,
    IOptionsMonitor<PollingOptions> pollingOptions,
    TimeProvider timeProvider,
    ILogger<ScoreboardPoller> logger)
{
    /// <summary>However late a round ends, the next one waits at least this long.</summary>
    public static readonly TimeSpan MinDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A league due this soon is polled in the current round already, so leagues that are live at the same
    /// time are fetched together instead of each waking the poller for itself.
    /// </summary>
    public static readonly TimeSpan DueSlack = TimeSpan.FromSeconds(2);

    /// <summary>How long a round waits for its answers. Nearly all are there within a second.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <returns>How long to wait before the next round.</returns>
    public async Task<TimeSpan> PollAsync(CancellationToken cancellationToken)
    {
        var options = pollingOptions.CurrentValue;
        var today = IstanbulTime.Today(timeProvider);
        schedule.ForgetBefore(today.AddDays(-1));

        var days = await GetDaysToPollAsync(today, cancellationToken);
        var dueBefore = timeProvider.GetUtcNow() + DueSlack;
        var fetches = days
            .Where(day => schedule.IsDue(day.LeagueCode, day.Date, dueBefore) && schedule.TryBegin(Work(day)))
            .Select(day => FetchAsync(day, options, cancellationToken))
            .ToList();
        await WaitAsync(Task.WhenAll(fetches), cancellationToken);

        // Everything known by now: what just came in, and the last good snapshots of those not due, slow or failing.
        var knownMatches = new List<Match>();
        foreach (var (leagueCode, date) in days)
        {
            knownMatches.AddRange((await store.GetAsync(leagueCode, date, cancellationToken))?.Scoreboard.Matches ?? []);
        }

        // After the scoreboards, so the details pushed to open match pages are never behind the scores.
        await WaitAsync(detailRefresher.RefreshAsync(knownMatches, cancellationToken), cancellationToken);

        var delay = DelayUntilNextRound(days, today, options);
        LogPollCompleted(knownMatches.Count, knownMatches.Count(m => m.Status.IsInPlay()), delay);
        return delay;
    }

    /// <summary>Fetches one league's day. Never throws: whatever goes wrong is this league's alone.</summary>
    private async Task FetchAsync((string LeagueCode, DateOnly Date) day, PollingOptions options, CancellationToken cancellationToken)
    {
        var (leagueCode, date) = day;
        try
        {
            LeagueScoreboard scoreboard;
            await schedule.FetchSlots.WaitAsync(cancellationToken);
            try
            {
                scoreboard = await provider.GetScoreboardAsync(leagueCode, date, cancellationToken);
            }
            finally
            {
                schedule.FetchSlots.Release();
            }

            var previous = (await store.GetAsync(leagueCode, date, cancellationToken))?.Scoreboard;
            var now = timeProvider.GetUtcNow();
            await store.SetAsync(new ScoreboardSnapshot(scoreboard, now), cancellationToken);
            schedule.Set(leagueCode, date, now + PollingIntervalCalculator.Calculate(scoreboard.Matches, now, options));
            foreach (var match in scoreboard.Matches)
            {
                observedTimelines.Look(match);
            }

            // Store first, then push: a client that reacts by calling the REST API sees the new state.
            await PublishAsync(day, MatchChangeDetector.Detect(previous, scoreboard), MatchChangeDetector.ListChanged(previous, scoreboard), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            // Keep serving the last good snapshot; still use it to plan the next poll, which comes sooner.
            LogFetchFailed(ex, leagueCode, date);
            var cached = await store.GetAsync(leagueCode, date, CancellationToken.None);
            var now = timeProvider.GetUtcNow();
            var retry = PollingIntervalCalculator.Calculate(cached?.Scoreboard.Matches ?? [], now, options);
            // Down for a moment, a league with a match in play is asked again at once. Turned away, it isn't.
            var isRefused = ex is FootballDataProviderException { IsRefusal: true };
            schedule.Set(leagueCode, date, now + (isRefused || retry > options.ErrorRetryInterval ? options.ErrorRetryInterval : retry));
        }
        finally
        {
            schedule.End(Work(day));
        }
    }

    /// <summary>Waits until the work is done or <see cref="Patience"/> is at its end; the work itself goes on.</summary>
    private async Task WaitAsync(Task work, CancellationToken cancellationToken)
    {
        if (!work.IsCompleted)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await Task.WhenAny(work, Task.Delay(Patience, timeProvider, patience.Token));
            await patience.CancelAsync();
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Counted from when each league was fetched, so a slow round doesn't stretch the rhythm of the live ones.</summary>
    private TimeSpan DelayUntilNextRound(IReadOnlyList<(string LeagueCode, DateOnly Date)> days, DateOnly today, PollingOptions options)
    {
        var now = timeProvider.GetUtcNow();
        var longest = options.IdleInterval;

        // A new day has to be asked for as soon as it begins, or the site would have no matches for a quarter of an hour.
        var untilTomorrow = IstanbulTime.StartOf(today.AddDays(1)) - now;
        if (untilTomorrow < longest)
        {
            longest = untilTomorrow;
        }

        foreach (var day in days)
        {
            // Whoever is still on their way has no due time yet: look again soon.
            var delay = schedule.IsRunning(Work(day)) ? DueSlack : schedule.DueAt(day.LeagueCode, day.Date) - now;
            if (delay < longest)
            {
                longest = delay.Value;
            }
        }

        return longest < MinDelay ? MinDelay : longest;
    }

    private static string Work((string LeagueCode, DateOnly Date) day) => $"day:{day.LeagueCode}:{day.Date:yyyyMMdd}";

    /// <summary>
    /// Push is best effort: the store is already updated, so a failed push only delays clients
    /// until their next refresh. It must never fail the poll or affect the polling schedule.
    /// </summary>
    private async Task PublishAsync(
        (string LeagueCode, DateOnly Date) day, IReadOnlyList<MatchChange> changes, bool listChanged, CancellationToken cancellationToken)
    {
        try
        {
            if (changes.Count > 0)
            {
                // A goal, kickoff or whistle is notified right away, not at the notifier's next regular round.
                notificationSignal.Raise();
                await publisher.PublishAsync(changes, cancellationToken);
            }

            if (listChanged)
            {
                await publisher.PublishListChangedAsync(day.LeagueCode, day.Date, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogPublishFailed(ex, changes.Count);
        }
    }

    /// <summary>
    /// Always today (Istanbul), and first: right after a start it is what visitors are waiting for. Also yesterday
    /// while it still has active matches, so a Champions League game running past midnight keeps updating until full
    /// time. Yesterday is also polled when we know nothing about it yet (e.g. right after a restart at 00:30),
    /// otherwise such a game would never be noticed.
    /// </summary>
    private async Task<IReadOnlyList<(string LeagueCode, DateOnly Date)>> GetDaysToPollAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var leagues = footballOptions.CurrentValue.Leagues;
        var yesterday = today.AddDays(-1);
        var now = timeProvider.GetUtcNow();
        var days = leagues.Select(leagueCode => (leagueCode, today)).ToList();
        foreach (var leagueCode in leagues)
        {
            var snapshot = await store.GetAsync(leagueCode, yesterday, cancellationToken);
            if (snapshot is null || snapshot.Scoreboard.Matches.Any(m => PollingIntervalCalculator.IsActive(m, now)))
            {
                days.Add((leagueCode, yesterday));
            }
        }

        return days;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fetching {LeagueCode} for {Date} failed; serving cached data")]
    private partial void LogFetchFailed(Exception exception, string leagueCode, DateOnly date);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing {ChangeCount} match changes failed")]
    private partial void LogPublishFailed(Exception exception, int changeCount);

    // Every five seconds while matches are in play: too much for the live site's log.
    [LoggerMessage(Level = LogLevel.Debug, Message = "Poll completed: {MatchCount} matches, {LiveCount} live. Next poll in {Delay}")]
    private partial void LogPollCompleted(int matchCount, int liveCount, TimeSpan delay);
}
