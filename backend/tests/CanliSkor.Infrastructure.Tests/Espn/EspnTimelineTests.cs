using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.Espn.Dtos;

namespace CanliSkor.Infrastructure.Tests.Espn;

/// <summary>Shots and corners from the commentary of Valencia - Real Sociedad.</summary>
public class EspnTimelineTests
{
    private static EspnCommentary Play(
        string id, string type, string clock, double seconds, string team, string? player = null, double x = 0, double y = 0, int period = 1) => new(
        new EspnCommentaryPlay(
            id, new EspnKeyEventType(type), new EspnClock(clock, seconds), new EspnCommentaryTeam(team),
            player is null ? null : [new EspnParticipant(new EspnAthlete(player))], new EspnPeriod(period), x, y));

    private static MatchTimeline? Map(params EspnCommentary[] commentary) => Map(null, commentary);

    private static MatchTimeline? Map(IReadOnlyList<EspnRoster>? rosters, params EspnCommentary[] commentary) =>
        EspnSummaryMapper.Map(FixtureLoader.LoadSummary("summary-esp1-finished.json") with { Commentary = commentary, Rosters = rosters }, "esp.1")!.Timeline;

    [Fact]
    public void Shots_and_corners_come_in_match_order_with_their_places()
    {
        var timeline = Map(
            Play("4", "goal---header", "46'", 2760, "Real Sociedad", "Luka Sucic", 94.5, 48, period: 2),
            Play("1", "shot-off-target", "3'", 170, "Valencia", "Hugo Duro", 82, 61.5),
            Play("2", "corner-awarded", "45'+2'", 2700, "Valencia", x: 100, y: 31.5),
            Play("3", "foul", "9'", 500, "Valencia", "Hugo Duro", 40, 40),
            Play("5", "shot-hit-woodwork", "50'", 2990, "Valencia", "Hugo Duro", 88, 50, period: 2),
            Play("6", "shot-blocked", "51'", 3050, "Valencia", "Hugo Duro", 88, 50, period: 2));

        Assert.Equal(TimelineSource.Commentary, timeline!.Source);
        Assert.Empty(timeline.Seen);
        Assert.Equal(
        [
            new MatchAction(MatchActionType.ShotOffTarget, TeamSide.Home, "3'", "1", "Hugo Duro", null, 82, 61.5),
            new MatchAction(MatchActionType.Corner, TeamSide.Home, "45'+2'"),
            new MatchAction(MatchActionType.Goal, TeamSide.Away, "46'", "4", "Luka Sucic", null, 94.5, 48),
            new MatchAction(MatchActionType.ShotOnWoodwork, TeamSide.Home, "50'", "5", "Hugo Duro", null, 88, 50),
            new MatchAction(MatchActionType.ShotBlocked, TeamSide.Home, "51'", "6", "Hugo Duro", null, 88, 50),
        ], timeline.Actions);
    }

    [Fact]
    public void A_sentence_counts_where_its_play_is_missing_or_wrong()
    {
        static EspnCommentary Line(string text, string clock, double seconds, EspnCommentary? play = null) =>
            new(play?.Play, text, Time: new EspnClock(clock, seconds));

        var timeline = Map(
            Line("Corner, Real  Sociédad. Conceded by Hugo Duro.", "45'+4'", 2700),
            Line("Attempt saved. Luka Sucic (Real Sociedad) right footed shot from the centre of the box is saved.", "45'+5'", 2700,
                Play("7", "shot-blocked", "45'+5'", 2700, "Valencia", "Luka Sucic", 88, 50)),
            Line("Attempt blocked. Hugo Duro (Valencia) header from the centre of the box is blocked.", "47'", 2800),
            Line("Attempt missed. Hugo Duro (Valencia) header is too high.", "105'+1'", 6300),
            Line("Corner, Somebody Else. Conceded by Hugo Duro.", "50'", 3000),
            Line("Foul by Hugo Duro (Valencia).", "51'", 3050));

        Assert.Equal(
        [
            new MatchAction(MatchActionType.Corner, TeamSide.Away, "45'+4'"),
            new MatchAction(MatchActionType.ShotOnTarget, TeamSide.Away, "45'+5'", "7", "Luka Sucic", null, 88, 50),
            new MatchAction(MatchActionType.ShotBlocked, TeamSide.Home, "47'", null, "Hugo Duro"),
            new MatchAction(MatchActionType.ShotOffTarget, TeamSide.Home, "105'+1'", null, "Hugo Duro"),
        ], timeline!.Actions);
    }

    [Fact]
    public void Own_goals_and_the_penalty_shoot_out_are_no_shots_of_the_match()
    {
        var timeline = Map(
            Play("1", "penalty---scored", "20'", 1200, "Valencia", "Hugo Duro", 88.5, 50),
            Play("2", "own-goal", "30'", 1800, "Real Sociedad", "Luken Beitia", 5, 50),
            Play("3", "penalty---scored", "120'", 7200, "Valencia", "Hugo Duro", 88.5, 50, period: 5),
            Play("4", "penalty---saved", "120'", 7200, "Real Sociedad", "Luka Sucic", 88.5, 50, period: 5));

        var only = Assert.Single(timeline!.Actions);
        Assert.Equal((MatchActionType.Goal, true, "20'"), (only.Type, only.IsPenalty, only.Clock));
    }

    [Fact]
    public void Players_get_their_ids_from_the_line_ups_unless_two_have_the_same_name()
    {
        static EspnRosterEntry Entry(string id, string name, string position = "F") =>
            new(true, "9", new EspnAthlete(name, id), new EspnPosition(position), false, false, null, null, null);
        IReadOnlyList<EspnRoster> rosters =
        [
            new("home", "4-4-2", null, [Entry("1", "Hugo Duro"), Entry("2", "Pepe"), Entry("9", "Keeper", "G")]),
            new("away", "4-4-2", null, [Entry("3", "Pepe")]),
        ];

        var timeline = Map(
            rosters,
            Play("1", "shot-off-target", "3'", 170, "Valencia", "Hugo Duro", 82, 61.5),
            Play("2", "shot-off-target", "4'", 230, "Valencia", "Pepe", 82, 61.5),
            // Filed under the goalkeeper who saved it: it was the others' penalty, and the place isn't the shot's.
            Play("3", "penalty---saved", "5'", 290, "Valencia", "Keeper", 6, 50));

        Assert.Equal(["1", null, null], timeline!.Actions.Select(a => a.PlayerId));
        Assert.Equal(new MatchAction(MatchActionType.ShotOnTarget, TeamSide.Away, "5'", "3", IsPenalty: true), timeline.Actions[2]);
    }

    [Fact]
    public void A_commentary_of_goals_alone_is_no_timeline()
    {
        // The Süper Lig: goals, cards and substitutions, all at place 0.
        Assert.Null(Map(Play("1", "goal", "20'", 1200, "Valencia", "Hugo Duro"), Play("2", "yellow-card", "21'", 1260, "Valencia", "Hugo Duro")));
        Assert.Null(Map());
    }

    [Fact]
    public void Somebody_elses_name_is_put_right_here_too()
    {
        static EspnRosterEntry Entry(string id, string name) =>
            new(true, "8", new EspnAthlete(name, id), new EspnPosition("AM"), false, false, null, null, null);
        var detail = EspnSummaryMapper.Map(
            FixtureLoader.LoadSummary("summary-esp1-finished.json") with
            {
                Commentary = [Play("1", "shot-off-target", "3'", 170, "Valencia", "Gabriel Gomes", 82, 61.5)],
                Rosters = [new EspnRoster("home", "4-4-2", null, [Entry("268478", "Gabriel Gomes")])],
            }, "esp.1")!;

        Assert.Equal("Gabriel Sara", EspnCorrections.Apply(detail).Timeline!.Actions[0].Player);
    }

    [Theory]
    [InlineData("in", "61.8", "38.2", true, 61.8)]
    [InlineData("in", "0", "0", true, null)]
    [InlineData("post", "61.8", "38.2", false, null)]
    public void The_scoreboard_has_the_part_of_the_season_and_in_play_the_counts(string state, string home, string away, bool hasTotals, double? ball)
    {
        static string Team(string side, string id, int shots, string ball) => $$"""
            {"homeAway":"{{side}}","score":"0","team":{"id":"{{id}}","displayName":"T{{id}}"},
             "statistics":[{"name":"possessionPct","displayValue":"{{ball}}"},{"name":"wonCorners","displayValue":"4"},{"name":"shotsOnTarget","displayValue":"2"},{"name":"totalShots","displayValue":"{{shots}}"}]}
            """;
        var scoreboard = EspnScoreboardMapper.Map(FixtureLoader.Deserialize($$$"""
            {"events":[{"id":"1","date":"2026-12-20T17:00Z","season":{"year":2026,"slug":"league-phase"},
              "status":{"displayClock":"30'","type":{"state":"{{{state}}}"}},
              "competitions":[{"competitors":[{{{Team("home", "1", 7, home)}}},{{{Team("away", "2", 5, away)}}}]}]}]}
            """), "tur.1", new DateOnly(2026, 12, 20));

        var match = Assert.Single(scoreboard.Matches);
        Assert.Equal("league-phase", match.Stage);
        Assert.Equal(hasTotals ? new MatchTotals(new TeamTotals(7, 2, 4), new TeamTotals(5, 2, 4), ball) : null, match.Totals);
    }
}
