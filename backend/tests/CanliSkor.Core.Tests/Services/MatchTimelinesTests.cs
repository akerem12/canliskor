using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Services;

public class MatchTimelinesTests
{
    private static readonly Match Live = new(
        "1", "tur.1", new DateTimeOffset(2026, 12, 20, 17, 0, 0, TimeSpan.Zero), MatchStatus.Live, "1'",
        new Team("1", "Home", "Home", null), new Team("2", "Away", "Away", null), new Score(0, 0));

    private readonly FakeTimeProvider _time = new(Live.KickoffUtc);
    private readonly ObservedTimelines _observed;
    private readonly MatchTimelines _timelines;

    public MatchTimelinesTests()
    {
        _observed = new ObservedTimelines(_time);
        _timelines = new MatchTimelines(_observed);
    }

    private void Look(string clock, TeamTotals home, TeamTotals? away = null, double? ball = null)
    {
        _time.Advance(TimeSpan.FromSeconds(10));
        _observed.Look(Live with { Clock = clock, Totals = new MatchTotals(home, away ?? new TeamTotals(0, 0, 0), ball) });
    }

    private static MatchEvent Event(MatchEventType type, string clock, TeamSide side = TeamSide.Home, string player = "Nine") => new(type, clock, side, player, null, "9");

    private IReadOnlyList<MatchAction> With(params MatchEvent[] events) => _timelines.Of(new MatchDetail(Live, events, []))!.Actions;

    [Fact]
    public void A_goal_is_the_shot_on_target_it_came_from_and_not_a_second_one()
    {
        Look("1'", new(0, 0, 0), ball: 50);
        Look("20'", new(1, 0, 0));
        Look("22'", new(2, 1, 0));

        Assert.Equal(
            [new MatchAction(MatchActionType.OtherShot, TeamSide.Home, "20'"), new MatchAction(MatchActionType.Goal, TeamSide.Home, "21'", Player: "Nine", PlayerId: "9")],
            With(Event(MatchEventType.Goal, "21'")));
    }

    [Fact]
    public void A_goal_whose_count_has_yet_to_follow_is_there_at_once()
    {
        Look("1'", new(0, 0, 0), ball: 50);
        Look("20'", new(0, 0, 1));

        var goal = Event(MatchEventType.Goal, "21'");
        Assert.Equal([MatchActionType.Corner, MatchActionType.Goal], With(goal).Select(a => a.Type));

        // Then it does: still one.
        Look("21'", new(1, 1, 1));
        Assert.Equal([MatchActionType.Corner, MatchActionType.Goal], With(goal).Select(a => a.Type));

        // And VAR takes the goal back, but not the shot.
        Assert.Equal([MatchActionType.Corner, MatchActionType.ShotOnTarget], With().Select(a => a.Type));
    }

    [Fact]
    public void Two_goals_in_a_minute_are_two_shots_and_one_from_before_we_looked_is_none()
    {
        Look("30'", new(5, 3, 1));
        Look("31'", new(7, 5, 1));

        var actions = With(Event(MatchEventType.Goal, "12'"), Event(MatchEventType.Goal, "31'"), Event(MatchEventType.PenaltyGoal, "31'"));

        Assert.Equal([("31'", MatchActionType.Goal, false), ("31'", MatchActionType.Goal, true)], actions.Select(a => (a.Clock, a.Type, a.IsPenalty)));
    }

    [Fact]
    public void A_missed_penalty_is_one_shot_and_an_own_goal_nobodys()
    {
        Look("1'", new(0, 0, 0), ball: 50);
        Look("60'", new(1, 1, 0));

        var missed = Assert.Single(With(Event(MatchEventType.PenaltyMissed, "60'"), Event(MatchEventType.OwnGoal, "55'")));
        Assert.Equal((MatchActionType.ShotOnTarget, true), (missed.Type, missed.IsPenalty));
    }

    [Fact]
    public void A_goal_alone_makes_no_timeline_where_nobody_counts()
    {
        Look("5'", new(0, 0, 0));
        Look("6'", new(0, 0, 0));

        Assert.Null(_timelines.Of(new MatchDetail(Live, [Event(MatchEventType.Goal, "6'")], [])));
    }

    [Fact]
    public void A_goal_the_provider_wrote_down_goes_when_VAR_takes_it_back()
    {
        MatchAction[] written = [Goal("10'", TeamSide.Home), Goal("30'", TeamSide.Home), Goal("31'", TeamSide.Away)];
        var detail = new MatchDetail(
            Live with { Clock = "35'", Score = new Score(1, 1) },
            [Event(MatchEventType.Goal, "10'"), Event(MatchEventType.Goal, "31'", TeamSide.Away)],
            [],
            Timeline: new MatchTimeline(TimelineSource.Commentary, written, []));

        Assert.Equal([written[0], written[2]], _timelines.Of(detail)!.Actions);
        // As long as the score has it, it stays.
        Assert.Equal(written, _timelines.Of(detail with { Match = detail.Match with { Score = new Score(2, 1) } })!.Actions);
    }

    [Fact]
    public void The_providers_own_timeline_goes_first_and_takes_the_ball_from_ours()
    {
        Look("1'", new(0, 0, 0), ball: 70);
        var written = new MatchTimeline(TimelineSource.Commentary, [new MatchAction(MatchActionType.Corner, TeamSide.Away, "3'")], []);

        var timeline = _timelines.Of(new MatchDetail(Live, [], [], Timeline: written))!;

        Assert.Equal(written.Actions, timeline.Actions);
        Assert.Equal([new PossessionPoint("1'", 70)], timeline.Possession);
        Assert.Null(new MatchTimelines(new ObservedTimelines(_time)).Of(new MatchDetail(Live, [], [])));
    }

    private static MatchAction Goal(string clock, TeamSide side) => new(MatchActionType.Goal, side, clock);
}
