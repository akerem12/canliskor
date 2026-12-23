using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>Source of career statistics. All of them come at once.</summary>
public interface IFormula1CareerProvider
{
    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IFormula1Careers> GetCareersAsync(CancellationToken cancellationToken = default);
}

/// <summary>Everyone's career, found by what <see cref="IFormula1DataProvider"/> knows of them: the two sources have different ids.</summary>
public interface IFormula1Careers
{
    /// <returns>Null for somebody who never entered a race.</returns>
    F1Career? Of(F1Driver driver);

    F1Career? Of(F1Constructor constructor);
}

/// <summary>Formula 1's own pictures of a season's drivers and teams.</summary>
public interface IFormula1OfficialPictures
{
    /// <summary>The driver in the team's race suit. There may be none, which shows only when it is loaded.</summary>
    F1Image Portrait(int season, F1Driver driver, F1Constructor team);

    F1Image Logo(int season, F1Constructor team);
}

/// <summary>Source of pictures of anybody, today's or of the past.</summary>
public interface IFormula1PictureProvider
{
    /// <summary>Photos of drivers, by the title of their article.</summary>
    /// <returns>Only the articles that have one.</returns>
    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyDictionary<string, F1Image>> GetPhotosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default);

    /// <summary>Logos of constructors, or whatever else stands for them.</summary>
    /// <inheritdoc cref="GetPhotosAsync"/>
    Task<IReadOnlyDictionary<string, F1Image>> GetLogosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default);
}
