using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>The teams of a league table by the season's results: at home, away and lately.</summary>
public static class TeamForms
{
    private const int Lately = 10;
    private const int Latest = 5;

    /// <param name="season">The league's matches with their stages, in kickoff order.</param>
    /// <returns>Without the tables that the results don't explain: then it isn't known which matches belong to them.</returns>
    public static LeagueForm Of(LeagueStandings standings, IReadOnlyList<Match> season, DateTimeOffset now) => new(
        standings.LeagueCode,
        [.. standings.Groups.Select(group => Of(group, season, now)).OfType<LeagueFormGroup>()]);

    private static LeagueFormGroup? Of(StandingsGroup group, IReadOnlyList<Match> season, DateTimeOffset now)
    {
        if (LiveTable.MatchesOf(group, season, now) is not { } matches)
        {
            return null;
        }

        var over = matches.Where(match => match.Status == MatchStatus.Finished && match.Score is not null).OrderBy(match => match.KickoffUtc).ToList();
        return over.Count == 0 ? null : new LeagueFormGroup(group.Name, [.. group.Rows.Select(row => Of(row.Team, over))]);
    }

    private static TeamForm Of(Team team, List<Match> matches)
    {
        var own = matches.Where(match => match.HomeTeam.Id == team.Id || match.AwayTeam.Id == team.Id).ToList();
        var results = own.Select(match => TeamRecord.Of(team.Id, match)).ToList();
        return new TeamForm(
            team,
            TeamRecord.Of(team.Id, own),
            TeamRecord.Of(team.Id, own.Where(match => match.HomeTeam.Id == team.Id)),
            TeamRecord.Of(team.Id, own.Where(match => match.AwayTeam.Id == team.Id)),
            TeamRecord.Of(team.Id, own.TakeLast(Lately)),
            TeamRecord.Of(team.Id, own.TakeLast(Latest)),
            CleanSheets: results.Count(result => result.GoalsAgainst == 0),
            Scoreless: results.Count(result => result.GoalsFor == 0),
            Last: [.. results.TakeLast(Latest).Select(result => result.Result)]);
    }
}
