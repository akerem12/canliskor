using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;

namespace CanliSkor.Core.Tests.Services;

public class AttackMomentumTests
{
    private static MatchDetail Match(string? clock, MatchStatus status = MatchStatus.Live, params MatchEvent[] events) => new(
        new Match("1", "tur.1", default, status, clock, new Team("1", "Home", "Home", null), new Team("2", "Away", "Away", null), new Score(0, 0)), events, []);

    private static MatchTimeline Written(params MatchAction[] actions) => new(TimelineSource.Commentary, actions, []);

    private static MatchAction Action(MatchActionType type, string clock, TeamSide side = TeamSide.Home) => new(type, side, clock);

    /// <summary>Version 1, by hand. Whoever changes it changes what the page says about it, and the version.</summary>
    [Fact]
    public void Version_1_is_what_it_was()
    {
        Assert.Equal("1", AttackMomentum.Version);
        Assert.Equal(
            [4, 3, 3, 1.5, 1.5, 1.5, 1],
            new[]
            {
                MatchActionType.Goal, MatchActionType.ShotOnTarget, MatchActionType.ShotOnWoodwork, MatchActionType.ShotOffTarget,
                MatchActionType.ShotBlocked, MatchActionType.OtherShot, MatchActionType.Corner,
            }.Select(type => AttackMomentum.WeightOf(Action(type, "1'"))));
        Assert.Equal(3.5, AttackMomentum.WeightOf(Action(MatchActionType.ShotOnTarget, "1'") with { X = 88, Y = 50 }));
        Assert.Equal(3, AttackMomentum.WeightOf(Action(MatchActionType.ShotOnTarget, "1'") with { X = 78, Y = 50 }));
    }

    [Fact]
    public void An_action_fades_within_five_minutes()
    {
        var half = Assert.Single(AttackMomentum.Of(Match("9'"), Written(Action(MatchActionType.ShotOnTarget, "3'"), Action(MatchActionType.Corner, "7'", TeamSide.Away)))!.Halves);

        Assert.Equal([0, 0, 3, 2.4, 1.8, 1.2, 0.6, 0, 0], half.Home);
        Assert.Equal([0, 0, 0, 0, 0, 0, 1, 0.8, 0.6], half.Away);
    }

    [Fact]
    public void One_attack_is_not_counted_three_times()
    {
        // Saved, the rebound blocked, a corner of it.
        var half = AttackMomentum.Of(Match("3'"), Written(Action(MatchActionType.ShotOnTarget, "3'"), Action(MatchActionType.ShotBlocked, "3'"), Action(MatchActionType.Corner, "3'")))!.Halves[0];

        Assert.Equal(3 + (1.5 + 1) * AttackMomentum.SameAttack, half.Home[2]);
    }

    [Fact]
    public void Added_time_comes_between_the_halves_and_nothing_is_carried_over_the_break()
    {
        var momentum = AttackMomentum.Of(Match("47'"), Written(Action(MatchActionType.Corner, "45'+3'"), Action(MatchActionType.ShotOffTarget, "46'", TeamSide.Away)))!;

        Assert.Equal([(0, 45, 48), (45, 45, 2)], momentum.Halves.Select(half => (half.After, half.Regular, half.Home.Count)));
        Assert.Equal(1, momentum.Halves[0].Home[^1]);
        Assert.Equal([0, 0], momentum.Halves[1].Home);
        Assert.Equal([1.5, 1.2], momentum.Halves[1].Away);
    }

    [Fact]
    public void The_break_a_finished_match_and_extra_time_have_all_their_minutes()
    {
        static IEnumerable<int> Lengths(MatchDetail detail, params MatchAction[] actions) => AttackMomentum.Of(detail, Written(actions))!.Halves.Select(half => half.Home.Count);

        Assert.Equal([45], Lengths(Match("45'", MatchStatus.HalfTime)));
        Assert.Equal([47], Lengths(Match(null, MatchStatus.HalfTime), Action(MatchActionType.Corner, "45'+2'")));
        Assert.Equal([45, 45], Lengths(Match("90'", MatchStatus.Finished)));
        Assert.Equal([45, 49, 15, 16], Lengths(Match("120'", MatchStatus.Finished, new MatchEvent(MatchEventType.YellowCard, "120'+1'", TeamSide.Home, "A", null)), Action(MatchActionType.Corner, "90'+4'")));
        Assert.Equal([45, 45, 7], Lengths(Match("97'")));
        Assert.Equal([0], Lengths(Match("0'")));
    }

    [Fact]
    public void Where_nobody_was_looking_nothing_is_known()
    {
        var timeline = new MatchTimeline(
            TimelineSource.Observed, [Action(MatchActionType.Corner, "2'"), Action(MatchActionType.OtherShot, "6'")], [new SeenSpan("1'", "2'"), new SeenSpan("5'", "6'")]);

        var half = AttackMomentum.Of(Match("9'"), timeline)!.Halves[0];

        Assert.Equal([0, 1, null, null, 0.4, 1.7, null, null, null], half.Home);
        Assert.Equal([0, 0, null, null, 0, 0, null, null, null], half.Away);
    }

    [Fact]
    public void The_scoreboard_being_a_little_behind_the_clock_is_no_gap()
    {
        var timeline = new MatchTimeline(TimelineSource.Observed, [], [new SeenSpan("1'", "6'")]);

        Assert.Equal(6, AttackMomentum.Of(Match("8'"), timeline)!.Halves[0].Home.Count);
        Assert.Equal(9, AttackMomentum.Of(Match("9'"), timeline)!.Halves[0].Home.Count);
    }

    [Fact]
    public void The_ball_counts_by_its_share_of_the_last_five_minutes()
    {
        // Even until the 60th minute, then 70 of 100 for five.
        var timeline = Written() with { Possession = [new("45'+1'", 50), new("60'", 50), new("65'", Math.Round(((50 * 61) + (70 * 5)) / 66.0, 1))] };

        var momentum = AttackMomentum.Of(Match("65'"), timeline)!;

        Assert.True(momentum.HasPossession);
        Assert.Equal(1, momentum.Halves[1].Home[^1]!.Value, 0.05);
        Assert.Equal(0, momentum.Halves[1].Away[^1]);
        Assert.False(AttackMomentum.Of(Match("65'"), Written())!.HasPossession);
    }

    [Fact]
    public void The_ball_alone_is_worth_no_more_than_a_shot_and_a_moment_of_it_nothing()
    {
        var timeline = Written() with { Possession = [new("1'", 100), new("2'", 0), new("5'", 2)] };

        var half = AttackMomentum.Of(Match("5'"), timeline)!.Halves[0];

        Assert.Equal([0, 0, 0, 0, 1.5], half.Away);
        Assert.Equal([0, 0, 0, 0, 0], half.Home);
    }

    [Fact]
    public void Nothing_before_kickoff_and_nothing_made_up()
    {
        Assert.Null(AttackMomentum.Of(Match(null, MatchStatus.Scheduled), Written()));
        Assert.Null(AttackMomentum.Of(Match(null, MatchStatus.Postponed), Written()));
        Assert.Null(AttackMomentum.Of(Match("90'", MatchStatus.Finished), null));
    }
}
