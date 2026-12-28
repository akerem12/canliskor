using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Services;

public class ObservedTimelinesTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 20, 17, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Kickoff);
    private readonly ObservedTimelines _observed;

    public ObservedTimelinesTests() => _observed = new ObservedTimelines(_time);

    /// <summary>Ten seconds after the last look, unless told otherwise.</summary>
    private void Look(string? clock, TeamTotals home, TeamTotals? away = null, int secondsLater = 10, MatchStatus status = MatchStatus.Live, double? ball = null)
    {
        _time.Advance(TimeSpan.FromSeconds(secondsLater));
        _observed.Look(new Match("1", "tur.1", Kickoff, status, clock, new Team("1", "Home", "Home", null), new Team("2", "Away", "Away", null), new Score(0, 0),
            Totals: new MatchTotals(home, away ?? new TeamTotals(0, 0, 0), ball)));
    }

    private MatchTimeline Timeline => _observed.Of("tur.1", "1")!;

    private static MatchAction Action(MatchActionType type, string clock, TeamSide side = TeamSide.Home) => new(type, side, clock);

    [Fact]
    public void A_count_that_goes_up_is_timed_by_when_it_did()
    {
        Look("1'", new(0, 0, 0));
        Look("4'", new(1, 0, 0));
        Look("4'", new(1, 0, 0));
        Look("7'", new(2, 1, 0), new(0, 0, 1));

        Assert.Equal(TimelineSource.Observed, Timeline.Source);
        Assert.Equal(
            [Action(MatchActionType.OtherShot, "4'"), Action(MatchActionType.ShotOnTarget, "7'"), Action(MatchActionType.Corner, "7'", TeamSide.Away)],
            Timeline.Actions);
        Assert.Equal([new SeenSpan("1'", "7'")], Timeline.Seen);
    }

    [Fact]
    public void What_happened_before_the_first_look_has_no_minute_and_is_left_out()
    {
        Look("30'", new(6, 2, 3));
        Look("31'", new(7, 2, 3));

        Assert.Equal([Action(MatchActionType.OtherShot, "31'")], Timeline.Actions);
        Assert.Equal([new SeenSpan("30'", "31'")], Timeline.Seen);
    }

    [Fact]
    public void A_first_look_with_nothing_counted_yet_knows_the_match_from_the_start()
    {
        Look("6'", new(0, 0, 0));
        Look("7'", new(1, 0, 0));

        Assert.Equal([new SeenSpan("1'", "7'")], Timeline.Seen);
        Assert.Equal([Action(MatchActionType.OtherShot, "7'")], Timeline.Actions);
    }

    [Fact]
    public void Nothing_but_zeros_may_mean_that_nobody_counts_and_is_no_timeline()
    {
        Look("1'", new(0, 0, 0));
        Look("2'", new(0, 0, 0));

        Assert.Null(_observed.Of("tur.1", "1"));
    }

    [Fact]
    public void Who_has_the_ball_shows_that_somebody_counts()
    {
        Look("1'", new(0, 0, 0));
        Look("2'", new(0, 0, 0), ball: 55);

        Assert.Equal([new SeenSpan("1'", "2'")], Timeline.Seen);
    }

    [Fact]
    public void Counting_that_begins_late_says_nothing_about_the_time_before()
    {
        for (var minute = 1; minute <= 30; minute++)
        {
            Look($"{minute}'", new(0, 0, 0), secondsLater: 60);
        }

        Look("31'", new(1, 0, 0), secondsLater: 60);
        Look("32'", new(2, 0, 0), secondsLater: 60);

        Assert.Equal([new SeenSpan("31'", "32'")], Timeline.Seen);
        Assert.Equal([Action(MatchActionType.OtherShot, "32'")], Timeline.Actions);
    }

    [Fact]
    public void A_long_pause_leaves_a_gap_and_nothing_from_it_is_timed()
    {
        Look("10'", new(1, 0, 0));
        Look("11'", new(2, 0, 0));
        Look("20'", new(5, 1, 2), secondsLater: 540);
        Look("21'", new(6, 1, 2));

        Assert.Equal([Action(MatchActionType.OtherShot, "11'"), Action(MatchActionType.OtherShot, "21'")], Timeline.Actions);
        Assert.Equal([new SeenSpan("10'", "11'"), new SeenSpan("20'", "21'")], Timeline.Seen);
    }

    [Fact]
    public void A_count_that_jumps_is_the_provider_catching_up()
    {
        Look("10'", new(1, 0, 0));
        Look("11'", new(5, 2, 1));

        Assert.Empty(Timeline.Actions);
        Assert.Equal([new SeenSpan("10'", "10'"), new SeenSpan("11'", "11'")], Timeline.Seen);
    }

    [Fact]
    public void An_older_answer_in_between_counts_nothing_twice()
    {
        Look("10'", new(1, 0, 0));
        Look("11'", new(2, 1, 0));
        Look("10'", new(1, 0, 0));
        Look("11'", new(2, 1, 0));

        Assert.Equal([Action(MatchActionType.ShotOnTarget, "11'")], Timeline.Actions);
    }

    [Fact]
    public void A_shot_can_turn_out_to_have_been_on_target_a_moment_later()
    {
        Look("10'", new(0, 0, 0));
        Look("11'", new(1, 0, 0), new(1, 0, 0));
        Look("11'", new(1, 1, 0), new(1, 0, 0));

        Assert.Equal([Action(MatchActionType.ShotOnTarget, "11'"), Action(MatchActionType.OtherShot, "11'", TeamSide.Away)], Timeline.Actions);
    }

    [Fact]
    public void What_is_taken_back_for_good_goes_and_the_next_one_counts()
    {
        Look("10'", new(0, 0, 0));
        Look("11'", new(1, 1, 0), new(0, 0, 1));
        Look("12'", new(2, 1, 0), new(0, 0, 1));

        // VAR: neither the shot on target nor the corner was one.
        for (var i = 0; i < 7; i++)
        {
            Look("13'", new(1, 0, 0), new(0, 0, 0));
        }

        Assert.Equal([Action(MatchActionType.OtherShot, "12'")], Timeline.Actions);

        Look("15'", new(2, 1, 0), new(0, 0, 0));
        Assert.Equal([Action(MatchActionType.OtherShot, "12'"), Action(MatchActionType.ShotOnTarget, "15'")], Timeline.Actions);
        Assert.Equal([new SeenSpan("1'", "15'")], Timeline.Seen);
    }

    [Fact]
    public void A_shot_on_target_can_turn_out_not_to_have_been()
    {
        Look("10'", new(0, 0, 0));
        Look("11'", new(1, 1, 0));
        for (var i = 0; i < 6; i++)
        {
            Look("12'", new(1, 0, 0));
        }

        Assert.Equal([Action(MatchActionType.OtherShot, "11'")], Timeline.Actions);
    }

    [Fact]
    public void Remembers_the_ball_once_a_minute()
    {
        Look("1'", new(0, 0, 0));
        Look("2'", new(0, 0, 0), ball: 61.0);
        Look("2'", new(0, 0, 0), ball: 60.5);
        Look("3'", new(0, 0, 0), ball: 60.5);
        Look(null, new(0, 0, 0), status: MatchStatus.HalfTime, ball: 60.4);

        Assert.Equal([new PossessionPoint("2'", 60.5), new PossessionPoint("3'", 60.5)], Timeline.Possession);
    }

    [Fact]
    public void The_break_is_no_gap()
    {
        Look("45'+2'", new(1, 0, 0));
        for (var i = 0; i < 15; i++)
        {
            Look(null, new(1, 0, 0), secondsLater: 60, status: MatchStatus.HalfTime);
        }

        Look("46'", new(2, 0, 0), secondsLater: 60);

        Assert.Equal([new SeenSpan("45'+2'", "46'")], Timeline.Seen);
        Assert.Equal([Action(MatchActionType.OtherShot, "46'")], Timeline.Actions);
    }

    [Fact]
    public void Matches_without_counts_or_not_in_play_have_no_timeline()
    {
        Look(null, new(0, 0, 0), status: MatchStatus.Scheduled);
        Look("90'", new(9, 3, 4), status: MatchStatus.Finished);
        _observed.Look(new Match("2", "tur.1", Kickoff, MatchStatus.Live, "5'", new Team("1", "Home", "Home", null), new Team("2", "Away", "Away", null), new Score(0, 0)));

        Assert.Null(_observed.Of("tur.1", "1"));
        Assert.Null(_observed.Of("tur.1", "2"));
    }
}
