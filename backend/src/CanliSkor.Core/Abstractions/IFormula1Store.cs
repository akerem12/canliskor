using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>Latest known Formula 1 data. A store of its own, so browsing old seasons can't push football data out.</summary>
public interface IFormula1Store
{
    Timestamped<T>? Get<T>(string key)
        where T : class;

    /// <param name="keep">Among the last to go when the store is full.</param>
    void Set<T>(string key, Timestamped<T> entry, bool keep)
        where T : class;
}
