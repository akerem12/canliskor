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
        (all, driver) => all.Of(driver),
        (driver, career, missing, picture) => new F1DriverProfile(driver, career, missing, picture),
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
        (all, constructor) => all.Of(constructor),
        (constructor, career, missing, picture) => new F1ConstructorProfile(constructor, career, missing, picture),
        cancellationToken);

    /// <summary>Photos of the drivers in a season's standings, by driver id. Apart from the standings, which don't wait for them.</summary>
    /// <returns>Null if there is no such season.</returns>
    /// <exception cref="Formula1DataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<F1Data<IReadOnlyDictionary<string, F1Picture>>?> GetDriverPhotosAsync(int season, CancellationToken cancellationToken = default) =>
        await GetDriverStandingsAsync(season, cancellationToken) is { } standings
            ? await GetPicturesAsync(
                $"photos:{season}", [.. standings.Value.Select(r => (r.Driver.Id, r.Driver.Article))], IsCurrent(season), pictures.GetPhotosAsync, cancellationToken)
            : null;

    /// <summary>Logos of the constructors in a season's standings, by constructor id.</summary>
    /// <inheritdoc cref="GetDriverPhotosAsync"/>
    public async Task<F1Data<IReadOnlyDictionary<string, F1Picture>>?> GetConstructorLogosAsync(int season, CancellationToken cancellationToken = default) =>
        await GetConstructorStandingsAsync(season, cancellationToken) is { } standings
            ? await GetPicturesAsync(
                $"logos:{season}", [.. standings.Value.Select(r => (r.Constructor.Id, r.Constructor.Article))], IsCurrent(season), pictures.GetLogosAsync, cancellationToken)
            : null;

    private async Task<F1Data<TProfile>?> GetProfileAsync<T, TProfile>(
        string id,
        string kind,
        Func<string, CancellationToken, Task<IReadOnlyList<T>>> load,
        Func<T, string?> articleOf,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, F1Picture>>> loadPictures,
        Func<IFormula1Careers, T, F1Career?> careerOf,
        Func<T, F1Career?, bool, F1Picture?, TProfile> profile,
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
        await Task.WhenAll(careers, picture);

        var all = await careers;
        return new F1Data<TProfile>(
            profile(subject, all is null ? null : careerOf(all.Value, subject), all is null, (await picture)?.Value.GetValueOrDefault(id)),
            all?.FetchedAtUtc ?? found.FetchedAtUtc,
            found.Outdated || all is null or { Outdated: true });
    }

    private Task<F1Data<IReadOnlyDictionary<string, F1Picture>>> GetPicturesAsync(
        string key,
        IReadOnlyList<(string Id, string? Article)> subjects,
        bool keep,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, F1Picture>>> load,
        CancellationToken cancellationToken) =>
        GetAsync<IReadOnlyDictionary<string, F1Picture>>(
            key,
            _ => PicturesRefreshAfter,
            keep,
            async ct =>
            {
                string[] articles = [.. subjects.Select(s => s.Article).OfType<string>().Distinct()];
                var byArticle = articles.Length == 0 ? new Dictionary<string, F1Picture>() : await load(articles, ct);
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
