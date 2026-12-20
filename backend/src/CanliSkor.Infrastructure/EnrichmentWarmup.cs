using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Options;
using CanliSkor.Infrastructure.Portraits;
using CanliSkor.Infrastructure.Transfermarkt;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure;

/// <summary>Pre-warms EA Sports FC's team index and Transfermarkt competition club lists at startup.</summary>
internal sealed class EnrichmentWarmup(
    TransfermarktEnrichmentService transfermarkt,
    PlayerPortraitService portraits,
    IOptionsMonitor<FootballOptions> footballOptions) : IEnrichmentWarmup
{
    public Task WarmUpAsync(CancellationToken cancellationToken) =>
        Task.WhenAll(
            portraits.WarmUpEaIndexAsync(cancellationToken),
            transfermarkt.WarmUpCompetitionsAsync(footballOptions.CurrentValue.Leagues, cancellationToken));
}
