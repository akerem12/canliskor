using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Core.Services;

/// <summary>
/// Formula 1 calendars, results and championships, loaded on request and cached. If the source fails, the last known
/// data is served, marked as outdated. Shares nothing with the football services, not even the limit on concurrent
/// fetches, so a slow Formula 1 source can't hold up live scores. Singleton: it remembers what failed lately.
/// </summary>
public sealed partial class Formula1Service(
    IFormula1DataProvider provider,
    IFormula1CareerProvider careerProvider,
    IFormula1PictureProvider pictures,
    IFormula1OfficialPictures officialPictures,
    IFormula1Store store,
    TimeProvider timeProvider,
    ILogger<Formula1Service> logger) : IDisposable
{
    public const int FirstSeason = 1950;

    /// <summary>Past seasons only change when the source corrects a mistake.</summary>
    public static readonly TimeSpan PastSeasonRefreshAfter = TimeSpan.FromDays(7);

    /// <summary>The season's list, its calendar, and results that have settled.</summary>
    public static readonly TimeSpan SettledRefreshAfter = TimeSpan.FromHours(6);

    /// <summary>Championships and winners change after a race, a few hours later at the source.</summary>
    public static readonly TimeSpan CurrentSeasonRefreshAfter = TimeSpan.FromMinutes(30);

    /// <summary>A result that is awaited, or that the stewards may still change.</summary>
    public static readonly TimeSpan NewResultRefreshAfter = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan ResultSettlesAfter = TimeSpan.FromDays(3);

    /// <summary>After a failure the source isn't asked for the same thing again for this long, however many visitors want it.</summary>
    public static readonly TimeSpan RetryFailedAfter = TimeSpan.FromMinutes(1);

    /// <summary>Far more than can fail within <see cref="RetryFailedAfter"/> under the source's own request limit.</summary>
    private const int MaxFailures = 500;

    private readonly OnDemandFetchGate _gate = new();
    private readonly ExpiringMap<string, bool> _failures = new(MaxFailures, timeProvider);

    /// <summary>Years with a championship, newest first.</summary>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<F1Data<IReadOnlyList<int>>> GetSeasonsAsync(CancellationToken cancellationToken = default)
    {
        var seasons = await GetAsync("seasons", _ => SettledRefreshAfter, keep: true, provider.GetSeasonsAsync, cancellationToken);
        return seasons with { Value = [.. seasons.Value.OrderDescending()] };
    }

    /// <summary>The season's races in order, with the winners of those already run. No races if the calendar isn't out.</summary>
    /// <returns>Null if there is no such season.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<F1Data<IReadOnlyList<F1CalendarEntry>>?> GetCalendarAsync(int season, CancellationToken cancellationToken = default)
    {
        if (!IsSeason(season))
        {
            return null;
        }

        var races = await GetRacesAsync(season, cancellationToken);
        var now = timeProvider.GetUtcNow();

        F1Data<IReadOnlyList<F1Winner>>? winners = null;
        var winnersMissing = false;
        if (races.Value.Any(r => r.StatusAt(now) == F1RaceStatus.Finished))
        {
            try
            {
                winners = await GetAsync(
                    $"winners:{season}", _ => ChangingRefreshAfter(season), IsCurrent(season), ct => provider.GetWinnersAsync(season, ct), cancellationToken);
            }
            catch (Formula1DataProviderException)
            {
                // Already logged. The calendar is worth showing without them.
                winnersMissing = true;
            }
        }

        var byRound = (winners?.Value ?? []).ToLookup(w => w.Round);
        return new F1Data<IReadOnlyList<F1CalendarEntry>>(
            [.. races.Value.Select(r => new F1CalendarEntry(r, r.StatusAt(now), [.. byRound[r.Round]]))],
            winners is not null && winners.FetchedAtUtc < races.FetchedAtUtc ? winners.FetchedAtUtc : races.FetchedAtUtc,
            races.Outdated || winnersMissing || winners is { Outdated: true });
    }

    /// <returns>Null if there is no such race.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public Task<F1Data<F1RaceResult>?> GetRaceAsync(int season, int round, CancellationToken cancellationToken = default) =>
        GetResultAsync(season, round, "results", race => race.StartUtc ?? F1Race.StartOf(race.Date), provider.GetRaceResultsAsync, cancellationToken);

    /// <returns>Null if there is no such race, or it has no sprint.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public Task<F1Data<F1RaceResult>?> GetSprintAsync(int season, int round, CancellationToken cancellationToken = default) =>
        GetResultAsync(
            season,
            round,
            "sprint",
            race => race.Sprint is { } sprint ? sprint.StartUtc ?? F1Race.StartOf(sprint.Date) : null,
            provider.GetSprintResultsAsync,
            cancellationToken);

    /// <returns>Null if there is no such season. No rows before its first race.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<F1Data<IReadOnlyList<F1DriverStanding>>?> GetDriverStandingsAsync(int season, CancellationToken cancellationToken = default) =>
        IsSeason(season)
            ? await GetAsync(
                $"drivers:{season}", _ => ChangingRefreshAfter(season), IsCurrent(season), ct => provider.GetDriverStandingsAsync(season, ct), cancellationToken)
            : null;

    /// <returns>Null if there is no such season. No rows before its first race, nor before 1958.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<F1Data<IReadOnlyList<F1ConstructorStanding>>?> GetConstructorStandingsAsync(int season, CancellationToken cancellationToken = default) =>
        IsSeason(season)
            ? await GetAsync(
                $"constructors:{season}", _ => ChangingRefreshAfter(season), IsCurrent(season), ct => provider.GetConstructorStandingsAsync(season, ct), cancellationToken)
            : null;

    public void Dispose() => _gate.Dispose();

    private Task<F1Data<IReadOnlyList<F1Race>>> GetRacesAsync(int season, CancellationToken cancellationToken) =>
        GetAsync(
            $"races:{season}",
            _ => IsCurrent(season) ? SettledRefreshAfter : PastSeasonRefreshAfter,
            IsCurrent(season),
            ct => provider.GetRacesAsync(season, ct),
            cancellationToken);

    /// <param name="startOf">When it starts; null if the race has none of it.</param>
    private async Task<F1Data<F1RaceResult>?> GetResultAsync(
        int season,
        int round,
        string kind,
        Func<F1Race, DateTimeOffset?> startOf,
        Func<int, int, CancellationToken, Task<IReadOnlyList<F1Result>>> load,
        CancellationToken cancellationToken)
    {
        if (!IsSeason(season))
        {
            return null;
        }

        // Only rounds in the calendar: made-up ones never reach the source.
        var races = await GetRacesAsync(season, cancellationToken);
        if (races.Value.FirstOrDefault(r => r.Round == round) is not { } race || startOf(race) is not { } start)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var status = race.StatusAt(now);
        if (now < start)
        {
            return new F1Data<F1RaceResult>(new F1RaceResult(race, status, []), races.FetchedAtUtc, races.Outdated);
        }

        var results = await GetAsync(
            $"{kind}:{season}:{round}",
            entry => entry.Value.Count == 0 || entry.FetchedAtUtc - start < ResultSettlesAfter ? NewResultRefreshAfter
                : IsCurrent(season) ? SettledRefreshAfter
                : PastSeasonRefreshAfter,
            keep: false,
            ct => load(season, round, ct),
            cancellationToken);
        return new F1Data<F1RaceResult>(new F1RaceResult(race, status, results.Value), results.FetchedAtUtc, results.Outdated);
    }

    /// <summary>Next year's calendar comes out before the year does.</summary>
    private bool IsSeason(int season) => season >= FirstSeason && season <= timeProvider.GetUtcNow().Year + 1;

    private bool IsCurrent(int season) => season >= timeProvider.GetUtcNow().Year;

    private TimeSpan ChangingRefreshAfter(int season) => IsCurrent(season) ? CurrentSeasonRefreshAfter : PastSeasonRefreshAfter;

    private async Task<F1Data<T>> GetAsync<T>(
        string key, Func<Timestamped<T>, TimeSpan> refreshAfter, bool keep, Func<CancellationToken, Task<T>> load, CancellationToken cancellationToken)
        where T : class
    {
        bool IsFresh(Timestamped<T> entry) => timeProvider.GetUtcNow() - entry.FetchedAtUtc < refreshAfter(entry);

        static F1Data<T> Data(Timestamped<T> entry, bool outdated) => new(entry.Value, entry.FetchedAtUtc, outdated);

        if (store.Get<T>(key) is { } known && IsFresh(known))
        {
            return Data(known, outdated: false);
        }

        // One request for the same thing at a time; the others wait for its answer.
        using (await _gate.AcquireKeyAsync(key, cancellationToken))
        {
            var cached = store.Get<T>(key);
            if (cached is not null && IsFresh(cached))
            {
                return Data(cached, outdated: false);
            }

            if (_failures.TryGet(key, out _))
            {
                return cached is not null
                    ? Data(cached, outdated: true)
                    : throw new Formula1DataProviderException($"Loading {key} failed a moment ago.");
            }

            try
            {
                var entry = new Timestamped<T>(await load(cancellationToken), timeProvider.GetUtcNow());
                store.Set(key, entry, keep);
                _failures.Remove(key);
                return Data(entry, outdated: false);
            }
            catch (Formula1DataProviderException ex)
            {
                _failures.Set(key, true, RetryFailedAfter);
                LogLoadFailed(ex, key);
                if (cached is null)
                {
                    throw;
                }

                return Data(cached, outdated: true);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading Formula 1 {Key} failed; going on with what is cached, if anything")]
    private partial void LogLoadFailed(Exception exception, string key);
}
