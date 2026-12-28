using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>What some matches add up to for one team.</summary>
public readonly record struct TeamRecord(int Wins, int Draws, int Losses, int GoalsFor, int GoalsAgainst)
{
    public int Played => Wins + Draws + Losses;

    public int Points => (3 * Wins) + Draws;

    public int GoalDifference => GoalsFor - GoalsAgainst;

    /// <summary>For the record of a single match.</summary>
    public MatchResult Result => Wins > 0 ? MatchResult.Win : Draws > 0 ? MatchResult.Draw : MatchResult.Loss;

    public static TeamRecord Of(StandingsRow row) => new(row.Wins, row.Draws, row.Losses, row.GoalsFor, row.GoalsAgainst);

    /// <summary>From the matches the team was in; those without a score count nothing.</summary>
    public static TeamRecord Of(string teamId, IEnumerable<Match> matches)
    {
        var record = default(TeamRecord);
        foreach (var match in matches)
        {
            record += Of(teamId, match);
        }

        return record;
    }

    public static TeamRecord Of(string teamId, Match match)
    {
        if (match.Score is not { } score || (match.HomeTeam.Id != teamId && match.AwayTeam.Id != teamId))
        {
            return default;
        }

        var (goalsFor, goalsAgainst) = match.HomeTeam.Id == teamId ? (score.Home, score.Away) : (score.Away, score.Home);
        return new TeamRecord(goalsFor > goalsAgainst ? 1 : 0, goalsFor == goalsAgainst ? 1 : 0, goalsFor < goalsAgainst ? 1 : 0, goalsFor, goalsAgainst);
    }

    public static TeamRecord operator +(TeamRecord a, TeamRecord b) =>
        new(a.Wins + b.Wins, a.Draws + b.Draws, a.Losses + b.Losses, a.GoalsFor + b.GoalsFor, a.GoalsAgainst + b.GoalsAgainst);

    public static TeamRecord operator -(TeamRecord a, TeamRecord b) =>
        new(a.Wins - b.Wins, a.Draws - b.Draws, a.Losses - b.Losses, a.GoalsFor - b.GoalsFor, a.GoalsAgainst - b.GoalsAgainst);
}
