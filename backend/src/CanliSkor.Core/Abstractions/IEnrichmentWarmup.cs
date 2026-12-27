namespace CanliSkor.Core.Abstractions;

/// <summary>Optional pre-warming, once the first scores are there, of slow third-party lookup indexes (EA teams, Transfermarkt club lists).</summary>
public interface IEnrichmentWarmup
{
    Task WarmUpAsync(CancellationToken cancellationToken);
}
