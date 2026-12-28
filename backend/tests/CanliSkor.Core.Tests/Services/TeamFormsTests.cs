using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;

namespace CanliSkor.Core.Tests.Services;

public class TeamFormsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);

    private static int _nextId;

    private static Match Match(string home, string away, int homeGoals, int awayGoals, double daysAgo, MatchStatus status = MatchStatus.Finished, string stage = "league") => new(
        $"f{Interlocked.Increment(ref _nextId)}", "eng.1", Now.AddDays(-daysAgo), status, null,
        new Team(home, home, home, null), new Team(away, away, away, null), new Score(homeGoals, awayGoals), Stage: stage);

    private static LeagueStandings Table(params Match[] results) => new("eng.1", "League",
    [
        new StandingsGroup("2026-27", [.. new[] { "A", "B" }.Select((id, i) =>
        {
            var r = TeamRecord.Of(id, results);
            return new StandingsRow(i + 1, new Team(id, id, id, null), r.Played, r.Wins, r.Draws, r.Losses, r.GoalsFor, r.GoalsAgainst, r.GoalDifference, r.Points, null, null);
        })]),
    ]);

    [Fact]
    public void Home_away_and_the_latest_matches_are_told_apart()
    {
        // A beats B at home six times by 1-0, then loses 0-2 away and draws 1-1 at home.
        Match[] results = [.. Enumerable.Range(0, 6).Select(i => Match("A", "B", 1, 0, 100 - i)), Match("B", "A", 2, 0, 20), Match("A", "B", 1, 1, 10)];

        var a = TeamForms.Of(Table(results), results, Now).Groups.Single().Teams[0];

        Assert.Equal("A", a.Team.Id);
        Assert.Equal(new TeamRecord(6, 1, 1, 7, 3), a.All);
        Assert.Equal(new TeamRecord(6, 1, 0, 7, 1), a.Home);
        Assert.Equal(new TeamRecord(0, 0, 1, 0, 2), a.Away);
        Assert.Equal(new TeamRecord(3, 1, 1, 4, 3), a.LastFive);
        Assert.Equal(a.All, a.LastTen);
        Assert.Equal((6, 1), (a.CleanSheets, a.Scoreless));
        Assert.Equal([MatchResult.Win, MatchResult.Win, MatchResult.Win, MatchResult.Loss, MatchResult.Draw], a.Last);
    }

    [Fact]
    public void Matches_of_another_stage_and_those_still_in_play_do_not_count()
    {
        Match[] results = [Match("A", "B", 1, 0, 30), Match("B", "A", 1, 0, 20)];
        var season = results.Append(Match("A", "B", 5, 0, 10, stage: "play-off")).Append(Match("A", "B", 3, 0, 0.04, MatchStatus.Live)).ToList();

        Assert.Equal(new TeamRecord(1, 0, 1, 1, 1), TeamForms.Of(Table(results), season, Now).Groups.Single().Teams[0].All);
    }

    [Fact]
    public void A_table_its_results_do_not_explain_is_left_out_and_so_is_one_before_the_first_match()
    {
        Match[] results = [Match("A", "B", 1, 0, 30), Match("B", "A", 1, 0, 20)];

        Assert.Empty(TeamForms.Of(Table(results), [Match("A", "B", 4, 4, 30)], Now).Groups);
        Assert.Empty(TeamForms.Of(Table(), [Match("A", "B", 0, 0, -3, MatchStatus.Scheduled) with { Score = null }], Now).Groups);
    }
}
