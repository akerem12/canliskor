using System.Text.RegularExpressions;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>Profiles of drivers and constructors, and the pictures next to the standings.</summary>
public sealed partial class Formula1Service
{
    /// <summary>The statistics change after a race; asking whether they did costs little.</summary>
    public static readonly TimeSpan CareersRefreshAfter = TimeSpan.FromHours(6);

    public static readonly TimeSpan PicturesRefreshAfter = TimeSpan.FromDays(1);

    /// <summary>A driver with career and photo. Either may be missing, if only its source fails.</summary>
    /// <returns>Null if there is no such driver.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public Task<F1Data<F1DriverProfile>?> GetDriverAsync(string id, CancellationToken cancellationToken = default) => GetProfileAsync(
        id,
        "driver",
        provider.GetDriverAsync,
        driver => driver.Article,
        pictures.GetPhotosAsync,
        (current, driver) => current.Portrait(driver, officialPictures),
        (all, driver) => all.Of(driver),
        (driver, career, missing, images) => new F1DriverProfile(driver, career, missing, images),
        cancellationToken);

    /// <summary>A constructor with its record and logo. Either may be missing, if only its source fails.</summary>
    /// <returns>Null if there is no such constructor.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public Task<F1Data<F1ConstructorProfile>?> GetConstructorAsync(string id, CancellationToken cancellationToken = default) => GetProfileAsync(
        id,
        "constructor",
        provider.GetConstructorAsync,
        constructor => constructor.Article,
        pictures.GetLogosAsync,
        (current, constructor) => current.Logo(constructor, officialPictures),
        (all, constructor) => all.Of(constructor),
        (constructor, career, missing, images) => new F1ConstructorProfile(constructor, career, missing, images),
        cancellationToken);

    /// <summary>Pictures of the drivers in a season's standings, by driver id, best first. Apart from the standings, which don't wait for them.</summary>
    /// <returns>Null if there is no such season.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<F1Data<IReadOnlyDictionary<string, IReadOnlyList<F1Image>>>?> GetDriverPicturesAsync(int season, CancellationToken cancellationToken = default) =>
        await GetDriverStandingsAsync(season, cancellationToken) is { } standings
            ? await GetSeasonPicturesAsync(
                $"photos:{season}",
                [.. standings.Value.Select(r => r.Driver)],
                driver => (driver.Id, driver.Article),
                IsCurrent(season),
                pictures.GetPhotosAsync,
                (current, driver) => current.Portrait(driver, officialPictures),
                cancellationToken)
            : null;

    /// <summary>Logos of the constructors in a season's standings, by constructor id, best first.</summary>
    /// <inheritdoc cref="GetDriverPicturesAsync"/>
    public async Task<F1Data<IReadOnlyDictionary<string, IReadOnlyList<F1Image>>>?> GetConstructorPicturesAsync(int season, CancellationToken cancellationToken = default) =>
        await GetConstructorStandingsAsync(season, cancellationToken) is { } standings
            ? await GetSeasonPicturesAsync(
                $"logos:{season}",
                [.. standings.Value.Select(r => r.Constructor)],
                constructor => (constructor.Id, constructor.Article),
                IsCurrent(season),
                pictures.GetLogosAsync,
                (current, constructor) => current.Logo(constructor, officialPictures),
                cancellationToken)
            : null;

    private async Task<F1Data<IReadOnlyDictionary<string, IReadOnlyList<F1Image>>>> GetSeasonPicturesAsync<T>(
        string key,
        IReadOnlyList<T> subjects,
        Func<T, (string Id, string? Article)> identify,
        bool keep,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, F1Image>>> load,
        Func<CurrentGrid, T, F1Image?> official,
        CancellationToken cancellationToken)
    {
        var loading = OrNullAsync(GetPicturesAsync(key, [.. subjects.Select(identify)], keep, load, cancellationToken));
        var grid = GetCurrentGridAsync(cancellationToken);
        await Task.WhenAll(loading, grid);

        var (found, current) = (await loading, await grid);
        return new F1Data<IReadOnlyDictionary<string, IReadOnlyList<F1Image>>>(
            (from subject in subjects.DistinctBy(s => identify(s).Id)
             let id = identify(subject).Id
             let images = BestFirst(official(current, subject), found?.Value.GetValueOrDefault(id))
             where images.Count > 0
             select (id, images)).ToDictionary(p => p.id, p => p.images),
            found?.FetchedAtUtc ?? timeProvider.GetUtcNow(),
            found is null or { Outdated: true });
    }

    private static IReadOnlyList<F1Image> BestFirst(params F1Image?[] images) => [.. images.OfType<F1Image>()];

    /// <summary>Who drives for whom now, or did in the last season until the new one has begun. Empty if that can't be loaded.</summary>
    private async Task<CurrentGrid> GetCurrentGridAsync(CancellationToken cancellationToken)
    {
        try
        {
            for (var season = timeProvider.GetUtcNow().Year; season >= timeProvider.GetUtcNow().Year - 1; season--)
            {
                var standings = await GetDriverStandingsAsync(season, cancellationToken);
                if (standings is not { Value.Count: > 0 })
                {
                    continue;
                }

                // The standings name every team of the season; a driver who changed is with the one of the last race.
                var teams = standings.Value.Where(r => r.Constructors.Count > 0).ToDictionary(r => r.Driver.Id, r => r.Constructors[^1]);
                foreach (var (driver, team) in await GetLastLineUpAsync(season, cancellationToken))
                {
                    teams[driver] = team;
                }

                return new CurrentGrid(season, teams);
            }
        }
        catch (Formula1DataProviderException)
        {
            // Already logged; there are other pictures.
        }

        return new CurrentGrid(0, new Dictionary<string, F1Constructor>());
    }

    private async Task<IEnumerable<(string Driver, F1Constructor Team)>> GetLastLineUpAsync(int season, CancellationToken cancellationToken)
    {
        try
        {
            var now = timeProvider.GetUtcNow();
            var races = await GetRacesAsync(season, cancellationToken);
            foreach (var race in races.Value.Where(r => r.StatusAt(now) == F1RaceStatus.Finished).Reverse().Take(2))
            {
                // The last one's result may not be in yet.
                if (await GetRaceAsync(season, race.Round, cancellationToken) is { Value.Results: { Count: > 0 } results })
                {
                    return from result in results where result.Constructor is not null select (result.Driver.Id, result.Constructor!);
                }
            }
        }
        catch (Formula1DataProviderException)
        {
            // Already logged; the standings will do.
        }

        return [];
    }

    private sealed record CurrentGrid(int Season, IReadOnlyDictionary<string, F1Constructor> TeamOfDriver)
    {
        public F1Image? Portrait(F1Driver driver, IFormula1OfficialPictures pictures) =>
            TeamOfDriver.TryGetValue(driver.Id, out var team) ? pictures.Portrait(Season, driver, team) : null;

        /// <summary>Also for the same team with another engine: "mclaren-ford".</summary>
        public F1Image? Logo(F1Constructor constructor, IFormula1OfficialPictures pictures) =>
            TeamOfDriver.Values.FirstOrDefault(t => t.Id == constructor.Id.Split('-')[0]) is { } team ? pictures.Logo(Season, team) : null;
    }

    private async Task<F1Data<TProfile>?> GetProfileAsync<T, TProfile>(
        string id,
        string kind,
        Func<string, CancellationToken, Task<IReadOnlyList<T>>> load,
        Func<T, string?> articleOf,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, F1Image>>> loadPictures,
        Func<CurrentGrid, T, F1Image?> official,
        Func<IFormula1Careers, T, F1Career?> careerOf,
        Func<T, F1Career?, bool, IReadOnlyList<F1Image>, TProfile> profile,
        CancellationToken cancellationToken)
        where T : class
        where TProfile : class
    {
        // What can't be an id never reaches the source.
        if (!IdShape().IsMatch(id))
        {
            return null;
        }

        // An unknown id is remembered too, as an empty list.
        var found = await GetAsync($"{kind}:{id}", _ => PastSeasonRefreshAfter, keep: false, ct => load(id, ct), cancellationToken);
        if (found.Value is not [var subject, ..])
        {
            return null;
        }

        var careers = OrNullAsync(GetAsync("careers", _ => CareersRefreshAfter, keep: true, careerProvider.GetCareersAsync, cancellationToken));
        var picture = OrNullAsync(GetPicturesAsync($"picture:{kind}:{id}", [(id, articleOf(subject))], keep: false, loadPictures, cancellationToken));
        var current = GetCurrentGridAsync(cancellationToken);
        await Task.WhenAll(careers, picture, current);

        var all = await careers;
        return new F1Data<TProfile>(
            profile(subject, all is null ? null : careerOf(all.Value, subject), all is null, BestFirst(official(await current, subject), (await picture)?.Value.GetValueOrDefault(id))),
            all?.FetchedAtUtc ?? found.FetchedAtUtc,
            found.Outdated || all is null or { Outdated: true });
    }

    private Task<F1Data<IReadOnlyDictionary<string, F1Image>>> GetPicturesAsync(
        string key,
        IReadOnlyList<(string Id, string? Article)> subjects,
        bool keep,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, F1Image>>> load,
        CancellationToken cancellationToken) =>
        GetAsync<IReadOnlyDictionary<string, F1Image>>(
            key,
            _ => PicturesRefreshAfter,
            keep,
            async ct =>
            {
                string[] articles = [.. subjects.Select(s => s.Article).OfType<string>().Distinct()];
                var byArticle = articles.Length == 0 ? new Dictionary<string, F1Image>() : await load(articles, ct);
                return (from subject in subjects.DistinctBy(s => s.Id)
                        where subject.Article is not null
                        let picture = byArticle.GetValueOrDefault(subject.Article!)
                        where picture is not null
                        select (subject.Id, picture)).ToDictionary(p => p.Id, p => p.picture);
            },
            cancellationToken);

    /// <summary>For the parts of a page that can be missing. The failure is already logged.</summary>
    private static async Task<F1Data<T>?> OrNullAsync<T>(Task<F1Data<T>> loading)
        where T : class
    {
        try
        {
            return await loading;
        }
        catch (Formula1DataProviderException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^[a-z0-9_-]{1,60}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdShape();
}
