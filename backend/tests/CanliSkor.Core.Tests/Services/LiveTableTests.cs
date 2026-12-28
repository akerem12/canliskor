using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;

namespace CanliSkor.Core.Tests.Services;

public class LiveTableTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);
    private const string Stage = "2026-27-season";

    private static int _nextId;

    private static Match Match(string home, string away, int homeGoals, int awayGoals, MatchStatus status = MatchStatus.Finished, double daysAgo = 10, string stage = Stage) => new(
        $"m{Interlocked.Increment(ref _nextId)}", "eng.1", Now.AddDays(-daysAgo), status, null,
        new Team(home, home, home, null), new Team(away, away, away, null), new Score(homeGoals, awayGoals), Stage: stage);

    private static Match Live(string home, string away, int homeGoals, int awayGoals) => Match(home, away, homeGoals, awayGoals, MatchStatus.Live, daysAgo: 0.04);

    /// <summary>The official table the given results make, in goal difference order.</summary>
    private static LeagueStandings Table(IEnumerable<string> teams, IEnumerable<Match> results, string league = "eng.1", TieBreakRule rule = TieBreakRule.GoalDifference)
    {
        var played = results.ToList();
        var rows = teams.Select(id =>
        {
            var r = TeamRecord.Of(id, played);
            return new StandingsRow(0, new Team(id, id, id, null), r.Played, r.Wins, r.Draws, r.Losses, r.GoalsFor, r.GoalsAgainst, r.GoalDifference, r.Points, null, null);
        }).ToList();
        var ordered = TieBreak.Order(rows, rule, played).Select((row, i) => row with { Rank = i + 1, Note = i == 0 ? "Champions League" : null }).ToList();
        return new LeagueStandings(league, "League", [new StandingsGroup("2026-27", ordered)]);
    }

    private static string Show(LiveStandings? live) =>
        string.Join(" ", live!.Groups.Single().Rows.Select(r => $"{r.Row.Team.Id}:{r.Row.Played}/{r.Row.Points}/{r.Row.GoalDifference}{(r.Change == 0 ? "" : r.Change.ToString("+0;-0"))}{(r.IsLive ? "*" : "")}"));

    private static readonly string[] Teams = ["A", "B", "C", "D"];

    // A 6 points, B 3 (+1), C 3 (-1), D 0.
    private static Match[] Earlier() => [Match("A", "B", 1, 0), Match("C", "D", 1, 0), Match("A", "C", 2, 0), Match("B", "D", 2, 0)];

    [Fact]
    public void A_match_in_play_counts_as_if_it_ended_now()
    {
        var earlier = Earlier();
        var playing = Live("C", "B", 2, 0);

        var live = LiveTable.Calculate(Table(Teams, earlier), [.. earlier, playing], Now);

        Assert.Equal("A:2/6/3 C:3/6/1+1* B:3/3/-1-1* D:2/0/-3", Show(live));
        Assert.Equal([playing], live!.Counted);
        Assert.Empty(live.NotCounted);
        // The place has the note, not the team, and ranks are counted anew.
        Assert.Equal(["Champions League", null, null, null], live.Groups[0].Rows.Select(r => r.Row.Note));
        Assert.Equal([1, 2, 3, 4], live.Groups[0].Rows.Select(r => r.Row.Rank));
    }

    [Fact]
    public void A_result_the_official_table_has_already_is_not_added_again()
    {
        var earlier = Earlier();
        var over = Match("C", "B", 2, 0, daysAgo: 0.1);

        Assert.Null(LiveTable.Calculate(Table(Teams, [.. earlier, over]), [.. earlier, over], Now));
    }

    [Fact]
    public void A_result_the_official_table_lacks_is_added()
    {
        var earlier = Earlier();
        var over = Match("C", "B", 2, 0, daysAgo: 0.1);

        var live = LiveTable.Calculate(Table(Teams, earlier), [.. earlier, over], Now);

        Assert.Equal("A:2/6/3 C:3/6/1+1 B:3/3/-1-1 D:2/0/-3", Show(live));
        Assert.Equal([over], live!.Counted);
    }

    [Fact]
    public void An_official_table_that_follows_the_match_is_brought_up_to_the_present_score_only()
    {
        var earlier = Earlier();
        var playing = Live("C", "B", 2, 1);
        // It took the match in at 1-1.
        var official = Table(Teams, [.. earlier, playing with { Score = new Score(1, 1) }]);

        Assert.Equal("A:2/6/3 C:3/6/0+1* B:3/3/0-1* D:2/0/-3", Show(LiveTable.Calculate(official, [.. earlier, playing], Now)));
    }

    [Fact]
    public void A_table_that_has_the_match_for_one_team_only_is_understood_as_well()
    {
        var earlier = Earlier();
        var playing = Live("C", "B", 2, 0);
        var before = Table(Teams, earlier).Groups[0].Rows.ToDictionary(row => row.Team.Id);
        var after = Table(Teams, [.. earlier, playing]).Groups[0].Rows.ToDictionary(row => row.Team.Id);
        var official = new LeagueStandings("eng.1", "League", [new StandingsGroup("2026-27", [before["A"], after["C"], before["B"], before["D"]])]);

        Assert.Equal("A:2/6/3 C:3/6/1* B:3/3/-1* D:2/0/-3", Show(LiveTable.Calculate(official, [.. earlier, playing], Now)));
    }

    [Fact]
    public void A_match_of_a_team_whose_row_cannot_be_explained_is_left_out_and_named()
    {
        string[] teams = ["A", "B", "C", "D", "E", "F", "G", "H"];
        var earlier = Earlier();
        var unclear = Live("C", "B", 2, 0);
        var clear = Live("E", "F", 1, 0);
        var table = Table(teams, earlier);
        // The league gave B another win 3-0 that isn't in the results.
        var official = table with
        {
            Groups = [table.Groups[0] with
            {
                Rows = [.. table.Groups[0].Rows.Select(row => row.Team.Id == "B" ? row with { Played = 3, Wins = 2, GoalsFor = 5, GoalDifference = 4, Points = 6 } : row).OrderByDescending(row => row.Points).ThenByDescending(row => row.GoalDifference)],
            }],
        };

        var live = LiveTable.Calculate(official, [.. earlier, unclear, clear], Now);

        Assert.Equal([clear], live!.Counted);
        Assert.Equal([unclear], live.NotCounted);
        Assert.Equal((3, 6), live.Groups[0].Rows.Where(r => r.Row.Team.Id == "B").Select(r => (r.Row.Played, r.Row.Points)).Single());
        Assert.Equal(3, live.Groups[0].Rows.Single(r => r.Row.Team.Id == "C").Row.Points);
        Assert.Equal(3, live.Groups[0].Rows.Single(r => r.Row.Team.Id == "E").Row.Points);
    }

    [Fact]
    public void Points_taken_away_by_the_league_stay_away()
    {
        var earlier = Earlier();
        var playing = Live("C", "B", 2, 0);
        var table = Table(Teams, earlier);
        // C has lost four points and is last.
        var rows = table.Groups[0].Rows.Select(row => row.Team.Id == "C" ? row with { Points = -1 } : row).OrderByDescending(row => row.Points).ToList();
        var official = table with { Groups = [table.Groups[0] with { Rows = rows }] };

        Assert.Equal("A:2/6/3 B:3/3/-1* C:3/2/1+1* D:2/0/-3-1", Show(LiveTable.Calculate(official, [.. earlier, playing], Now)));
    }

    [Fact]
    public void Only_results_of_the_part_of_the_season_the_table_is_of_count()
    {
        var earlier = Earlier();
        var cup = Match("D", "A", 5, 0, stage: "round-of-16");
        var playingCup = Live("A", "D", 0, 4) with { Stage = "round-of-16" };

        Assert.Null(LiveTable.Calculate(Table(Teams, earlier), [.. earlier, cup, playingCup], Now));
    }

    [Fact]
    public void The_first_matchday_starts_from_a_table_full_of_zeros()
    {
        var playing = Live("C", "B", 1, 0);
        Match[] season = [playing, Match("A", "D", 0, 0, MatchStatus.Scheduled, daysAgo: -1) with { Score = null }, Match("A", "B", 0, 0, MatchStatus.Scheduled, daysAgo: -90, stage: "final") with { Score = null }];

        Assert.Equal("C:1/3/1+2* A:0/0/0-1 D:0/0/0+1 B:1/0/-1-2*", Show(LiveTable.Calculate(Table(Teams, []), season, Now)));
    }

    [Fact]
    public void Without_a_match_today_there_is_nothing_to_add()
    {
        var earlier = Earlier();

        Assert.Null(LiveTable.Calculate(Table(Teams, earlier), earlier, Now));
    }

    [Fact]
    public void An_order_our_rules_do_not_lead_to_gives_no_live_table()
    {
        var earlier = Earlier();
        var playing = Live("C", "B", 2, 0);
        var table = Table(Teams, earlier);
        // C before B although B has the better goal difference: some other rule is at work.
        var rows = table.Groups[0].Rows;
        var official = table with { Groups = [table.Groups[0] with { Rows = [rows[0], rows[2], rows[1], rows[3]] }] };

        var live = LiveTable.Calculate(official, [.. earlier, playing], Now);

        Assert.Empty(live!.Groups);
        Assert.Empty(live.Counted);
        Assert.Equal([playing], live.NotCounted);
    }

    [Fact]
    public void A_match_between_two_groups_counts_in_both()
    {
        Match[] earlier = [Match("A", "B", 1, 0), Match("C", "D", 1, 0)];
        var between = Live("A", "C", 0, 1);
        var official = new LeagueStandings("arg.1", "Liga", [
            .. Table(["A", "B"], earlier).Groups.Select(g => g with { Name = "A" }),
            .. Table(["C", "D"], earlier).Groups.Select(g => g with { Name = "B" })]);

        var live = LiveTable.Calculate(official, [.. earlier, between], Now);

        Assert.Equal([3, 6], live!.Groups.Select(g => g.Rows[0].Row.Points));
        Assert.Equal([between], live.Counted);
    }

    private static StandingsRow Row(string id, IReadOnlyList<Match> results)
    {
        var r = TeamRecord.Of(id, results);
        return new StandingsRow(0, new Team(id, id, id, null), r.Played, r.Wins, r.Draws, r.Losses, r.GoalsFor, r.GoalsAgainst, r.GoalDifference, r.Points, null, null);
    }

    private static string Order(TieBreakRule rule, Match[] results, params string[] teams) =>
        string.Concat(TieBreak.Order([.. teams.Select(id => Row(id, results))], rule, results).Select(row => row.Team.Id));

    [Fact]
    public void Head_to_head_waits_for_both_matches_where_the_league_says_so()
    {
        // A beat B, but B has the better goal difference.
        Match[] once = [Match("A", "B", 1, 0), Match("B", "C", 5, 0), Match("D", "A", 1, 0)];
        Assert.Equal("BA", Order(TieBreakRule.HeadToHeadWhenComplete, once, "A", "B"));
        Assert.Equal("AB", Order(TieBreakRule.HeadToHead, once, "B", "A"));

        Match[] twice = [.. once, Match("B", "A", 0, 0)];
        Assert.Equal("AB", Order(TieBreakRule.HeadToHeadWhenComplete, twice, "B", "A"));
    }

    [Fact]
    public void Teams_still_level_after_head_to_head_are_compared_among_themselves()
    {
        // Between the three: C has the fewest points; A and B are level there, and A won their own match.
        Match[] results = [Match("A", "B", 1, 0), Match("B", "C", 1, 0), Match("C", "A", 1, 0), Match("B", "C", 1, 0), Match("A", "C", 1, 0),
            Match("C", "D", 9, 0)];
        Assert.Equal("ABC", Order(TieBreakRule.HeadToHead, results, "C", "B", "A"));
    }

    [Fact]
    public void Wins_come_before_goal_difference_in_brazil()
    {
        Match[] results = [Match("A", "X", 1, 0), Match("Y", "A", 5, 0), Match("Y", "A", 5, 0), Match("B", "X", 0, 0), Match("B", "Y", 0, 0), Match("B", "Z", 0, 0)];
        Assert.Equal("BA", Order(TieBreakRule.GoalDifference, results, "A", "B"));
        Assert.Equal("AB", Order(TieBreakRule.Wins, results, "B", "A"));
    }

    [Theory]
    [InlineData("tur.1", TieBreakRule.HeadToHeadWhenComplete)]
    [InlineData("esp.1", TieBreakRule.HeadToHeadWhenComplete)]
    [InlineData("eng.1", TieBreakRule.GoalDifference)]
    [InlineData("uefa.champions", TieBreakRule.GoalDifference)]
    [InlineData("uefa.nations", TieBreakRule.HeadToHead)]
    [InlineData("conmebol.libertadores", TieBreakRule.HeadToHead)]
    [InlineData("bra.1", TieBreakRule.Wins)]
    public void Each_league_has_its_rule(string league, TieBreakRule rule) => Assert.Equal(rule, TieBreak.RuleOf(league));
}
