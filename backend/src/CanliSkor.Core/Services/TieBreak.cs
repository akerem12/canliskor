using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>What decides between teams with the same points.</summary>
public enum TieBreakRule
{
    /// <summary>Goal difference, goals scored.</summary>
    GoalDifference,

    /// <summary>Wins, goal difference, goals scored.</summary>
    Wins,

    /// <summary>The matches between the teams (points, goal difference, goals), then goal difference and goals scored in all.</summary>
    HeadToHead,

    /// <summary>The same, but only once the teams have played all their matches against each other; until then goal difference.</summary>
    HeadToHeadWhenComplete,
}

/// <summary>
/// The followed leagues' own rules, as far as results decide. Fair play, a play-off and drawing lots come after these and
/// aren't known here: such teams stay in the official table's order. See the README for where the rules are from.
/// </summary>
public static class TieBreak
{
    public static TieBreakRule RuleOf(string leagueCode) => leagueCode switch
    {
        "tur.1" or "esp.1" => TieBreakRule.HeadToHeadWhenComplete,
        "uefa.nations" or "conmebol.libertadores" or "conmebol.sudamericana" => TieBreakRule.HeadToHead,
        "bra.1" => TieBreakRule.Wins,
        _ => TieBreakRule.GoalDifference,
    };

    /// <param name="rows">In the order that stands where the rule decides nothing.</param>
    /// <param name="results">Every result that is in the rows.</param>
    public static List<StandingsRow> Order(IReadOnlyList<StandingsRow> rows, TieBreakRule rule, IReadOnlyList<Match> results) =>
        rows.GroupBy(row => row.Points)
            .OrderByDescending(tied => tied.Key)
            .SelectMany(tied => Among([.. tied], rule, results))
            .ToList();

    private static IEnumerable<StandingsRow> Among(List<StandingsRow> tied, TieBreakRule rule, IReadOnlyList<Match> results)
    {
        if (tied.Count > 1 && rule is TieBreakRule.HeadToHead or TieBreakRule.HeadToHeadWhenComplete)
        {
            var ids = tied.Select(row => row.Team.Id).ToHashSet();
            var between = results.Where(match => ids.Contains(match.HomeTeam.Id) && ids.Contains(match.AwayTeam.Id)).ToList();
            if (rule == TieBreakRule.HeadToHead || HaveAllPlayed(ids, between))
            {
                var parts = tied
                    .Select(row => (Row: row, Record: TeamRecord.Of(row.Team.Id, between)))
                    .GroupBy(entry => (entry.Record.Points, entry.Record.GoalDifference, entry.Record.GoalsFor), entry => entry.Row)
                    .OrderByDescending(part => part.Key)
                    .ToList();
                if (parts.Count > 1)
                {
                    // Those still level are compared again, by the matches between them alone.
                    return parts.SelectMany(part => Among([.. part], rule, results));
                }
            }
        }

        // Sorting keeps the given order where these are the same too.
        return tied
            .OrderByDescending(row => rule == TieBreakRule.Wins ? row.Wins : 0)
            .ThenByDescending(row => row.GoalDifference)
            .ThenByDescending(row => row.GoalsFor);
    }

    /// <summary>Each of them at home to each other one.</summary>
    private static bool HaveAllPlayed(HashSet<string> ids, List<Match> between)
    {
        var played = between.Select(match => (match.HomeTeam.Id, match.AwayTeam.Id)).ToHashSet();
        return ids.All(home => ids.All(away => home == away || played.Contains((home, away))));
    }
}
