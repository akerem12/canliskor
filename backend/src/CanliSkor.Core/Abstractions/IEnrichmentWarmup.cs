namespace CanliSkor.Core.Abstractions;

/// <summary>Optional startup pre-warming of slow third-party lookup indexes (EA teams, Transfermarkt club lists).</summary>
public interface IEnrichmentWarmup
{
    Task WarmUpAsync(CancellationToken cancellationToken);
}
