using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>Players' numbers with the minutes they took, for a season and for single matches. Only asked when somebody wants to see them.</summary>
public interface IPlayerNumbersSource
{
    /// <returns>Null if the source knows nothing of this player in this competition.</returns>
    /// <exception cref="FootballDataProviderException">The source could not deliver data.</exception>
    Task<PlayerSeasonNumbers?> GetSeasonAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default);

    /// <param name="match">Over. Its numbers are remembered once they don't change any more.</param>
    /// <returns>Null if the player wasn't on the pitch after all, or the source has no numbers of the match.</returns>
    /// <exception cref="FootballDataProviderException">The source could not deliver data.</exception>
    Task<PlayerNumbers?> GetMatchAsync(Match match, string teamId, string playerId, CancellationToken cancellationToken = default);

    /// <param name="teams">The competition's teams. Whoever plays for another one is left out.</param>
    /// <returns>Null if the source doesn't know this competition. One without leaders has empty boards.</returns>
    /// <exception cref="FootballDataProviderException">The source could not deliver data.</exception>
    Task<LeaderBoards?> GetBoardsAsync(string leagueCode, BoardGroup group, IReadOnlyList<Team> teams, CancellationToken cancellationToken = default);
}

/// <summary>The latest season of a player in a competition; it need not be the present one.</summary>
/// <param name="Total">For all the player's teams together.</param>
/// <param name="Matches">
/// Those the player took part in, in no order. One between the player's present and former club may be there twice, once for each.
/// </param>
public sealed record PlayerSeasonNumbers(PlayerNumbers Total, IReadOnlyList<(string MatchId, string TeamId)> Matches);
