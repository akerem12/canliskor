using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// Man of the match: whoever has the highest rating once it is over. Only if nearly everybody who played a good part of
/// it is rated, in both teams, as the best of a few isn't the best of the match.
/// </summary>
public static class BestPlayer
{
    /// <summary>Whoever played less is neither chosen nor missed.</summary>
    public const int FewestMinutes = 45;

    /// <summary>So many of each team's players have to be rated.</summary>
    public const double LeastCoverage = 0.8;

    /// <returns>
    /// The player's id. Of two with the same rating the one with more goals, then more assists; null if that doesn't
    /// tell them apart either.
    /// </returns>
    public static string? Of(MatchDetail detail, IReadOnlyDictionary<string, PlayerRating> ratings)
    {
        if (detail is not { Match.Status: MatchStatus.Finished, Lineups: { } lineups }
            || !IsCovered(lineups.Home, ratings)
            || !IsCovered(lineups.Away, ratings))
        {
            return null;
        }

        var best = Players(lineups.Home).Concat(Players(lineups.Away))
            .Select(player => (player.Id, ratings.GetValueOrDefault(player.Id)?.Value, player.Stats.Goals, player.Stats.Assists))
            .Where(player => player.Value is not null)
            .OrderByDescending(player => player.Value).ThenByDescending(player => player.Goals).ThenByDescending(player => player.Assists)
            .Take(2)
            .ToList();
        return best switch
        {
            [var first, var second] when (first.Value, first.Goals, first.Assists) == (second.Value, second.Goals, second.Assists) => null,
            [var first, ..] => first.Id,
            _ => null,
        };
    }

    private static bool IsCovered(TeamLineup lineup, IReadOnlyDictionary<string, PlayerRating> ratings)
    {
        var players = Players(lineup).ToList();
        return players.Count > 0 && players.Count(player => ratings.GetValueOrDefault(player.Id)?.Value is not null) >= players.Count * LeastCoverage;
    }

    private static IEnumerable<LineupPlayer> Players(TeamLineup lineup) =>
        lineup.All().Where(player => player.MinutesPlayed >= FewestMinutes);
}
