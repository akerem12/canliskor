using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>
/// Source of Formula 1 data, apart from the football one: neither knows of the other. What the source doesn't have
/// (a season to come, a race not yet run) is an empty list.
/// </summary>
public interface IFormula1DataProvider
{
    /// <summary>Years with a championship, oldest first.</summary>
    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<int>> GetSeasonsAsync(CancellationToken cancellationToken = default);

    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1Race>> GetRacesAsync(int season, CancellationToken cancellationToken = default);

    /// <summary>The winners of every race of the season run so far.</summary>
    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1Winner>> GetWinnersAsync(int season, CancellationToken cancellationToken = default);

    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1Result>> GetRaceResultsAsync(int season, int round, CancellationToken cancellationToken = default);

    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1Result>> GetSprintResultsAsync(int season, int round, CancellationToken cancellationToken = default);

    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1DriverStanding>> GetDriverStandingsAsync(int season, CancellationToken cancellationToken = default);

    /// <summary>Empty before 1958, when the constructors' championship began.</summary>
    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1ConstructorStanding>> GetConstructorStandingsAsync(int season, CancellationToken cancellationToken = default);

    /// <returns>The driver, or nobody if the id is unknown.</returns>
    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1Driver>> GetDriverAsync(string id, CancellationToken cancellationToken = default);

    /// <returns>The constructor, or none if the id is unknown.</returns>
    /// <exception cref="Formula1DataProviderException">The provider could not deliver data.</exception>
    Task<IReadOnlyList<F1Constructor>> GetConstructorAsync(string id, CancellationToken cancellationToken = default);
}

/// <summary>Single failure type, so callers don't have to catch HTTP- or JSON-specific exceptions.</summary>
public sealed class Formula1DataProviderException(string message, Exception? innerException = null)
    : Exception(message, innerException);
