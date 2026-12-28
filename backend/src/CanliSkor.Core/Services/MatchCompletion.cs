using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// The last step before a match goes to a page, by request or by push, so that both always show the same: photos and
/// detailed statistics, who was on top, and the player ratings, which build on the statistics. Singleton.
/// </summary>
public sealed class MatchCompletion(IMatchDetailEnricher enricher, MatchTimelines timelines, PlayerRatings ratings)
{
    /// <summary>For somebody opening the match, who waits a little for what has to be loaded first.</summary>
    public async Task<MatchDetailSnapshot> CompleteAsync(MatchDetailSnapshot snapshot, CancellationToken cancellationToken = default) =>
        Add(snapshot with { Detail = await enricher.EnrichAsync(snapshot.Detail, cancellationToken) });

    /// <summary>With what is there already; what is missing is loaded for the next time.</summary>
    public MatchDetailSnapshot CompleteWithKnown(MatchDetailSnapshot snapshot) =>
        Add(snapshot with { Detail = enricher.AddKnown(snapshot.Detail) });

    private MatchDetailSnapshot Add(MatchDetailSnapshot snapshot) => ratings.AddTo(
        snapshot with { Detail = snapshot.Detail with { Momentum = AttackMomentum.Of(snapshot.Detail, timelines.Of(snapshot.Detail)) } },
        enricher.IsLoading(snapshot.Detail));
}
