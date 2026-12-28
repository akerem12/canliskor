using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>
/// Adds what makes a match page richer but isn't needed to follow the match: player photos, coaches and detailed
/// player statistics. They take dozens of requests to several sites, so they are loaded beside the match's own detail
/// and never with it: scores and notifications wait for none of this.
/// </summary>
public interface IMatchDetailEnricher
{
    /// <summary>For a page being opened: waits a few seconds, at most, if nothing suitable has been loaded yet.</summary>
    Task<MatchDetail> EnrichAsync(MatchDetail detail, CancellationToken cancellationToken = default);

    /// <summary>For the live push: adds what is known by now and never waits. Loads anew in the background when it is old.</summary>
    MatchDetail AddKnown(MatchDetail detail);

    /// <summary>Whether the players' statistics haven't come yet but still may, for a page that has to say why it has none.</summary>
    bool IsLoading(MatchDetail detail);
}
