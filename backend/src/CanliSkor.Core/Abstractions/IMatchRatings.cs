using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>
/// Somebody else's player ratings, an extra from a source of its own that allows few requests. Only registered if that
/// source is switched on. Nothing else depends on it: scores, events and notifications come from
/// <see cref="IFootballDataProvider"/>.
/// </summary>
public interface IMatchRatings
{
    /// <summary>
    /// Fetches what is due, if the source still allows it. Called in a steady rhythm by the server and never for a
    /// visitor's request, so opening or reloading a page can't cost a request. Never throws because of the source.
    /// </summary>
    /// <returns>The matches with new ratings.</returns>
    Task<IReadOnlyList<(string LeagueCode, string MatchId)>> RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>What is known by now, from memory. Null if the match has no ratings.</summary>
    MatchRatings? Get(string leagueCode, string matchId);
}
