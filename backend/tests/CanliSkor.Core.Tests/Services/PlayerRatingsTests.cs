using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Time.Testing;
using static CanliSkor.Core.Tests.Services.RatedMatch;

namespace CanliSkor.Core.Tests.Services;

/// <summary>Where a match's ratings come from, how they are remembered, and who was the best.</summary>
public class PlayerRatingsTests
{
    private readonly FakeTimeProvider _time = new(Kickoff.AddHours(1));

    [Fact]
    public void With_everything_switched_off_a_match_passes_through_untouched()
    {
        var snapshot = Snapshot();

        Assert.Same(snapshot, Ratings(own: false).AddTo(snapshot));
    }

    [Fact]
    public void Without_line_ups_there_is_nobody_to_rate()
    {
        var snapshot = Snapshot() with { Detail = Snapshot().Detail with { Lineups = null } };

        Assert.Same(snapshot, Ratings(own: true).AddTo(snapshot));
    }

    [Fact]
    public void Somebody_elses_ratings_go_first_and_are_not_filled_up_with_ours()
    {
        var others = new Others { Given = Given(("h2", 7.4m)) };
        var ratings = Ratings(own: true, others);

        var rated = ratings.AddTo(Snapshot()).Detail.Ratings!;
        Assert.Equal((RatingSource.ApiFootball, "h2"), (rated.Source, Assert.Single(rated.ByPlayer).Key));

        others.Given = null;
        var ours = ratings.AddTo(Snapshot()).Detail.Ratings!;
        Assert.Equal((RatingSource.CanliSkor, 22), (ours.Source, ours.ByPlayer.Count));
        Assert.All(ours.ByPlayer.Values, rating => Assert.NotNull(rating.Value));
    }

    /// <summary>Two rated of twenty-two, or the last ones from the first half: ours are better, all of them.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 31)]
    public void Somebody_elses_that_are_few_or_old_give_way_to_ours_as_a_whole(bool isThin, int minutesOld)
    {
        var others = new Others { Given = Given(("h2", 9.9m)) with { IsThin = isThin, UpdatedAtUtc = _time.GetUtcNow().AddMinutes(-minutesOld) } };

        var rated = Ratings(own: true, others).AddTo(Snapshot()).Detail;

        Assert.Equal(RatingSource.CanliSkor, rated.Ratings!.Source);
        Assert.DoesNotContain(rated.Ratings.ByPlayer.Values, rating => rating.Value == 9.9m);

        // Without ours they are still better than nothing.
        Assert.Equal(RatingSource.ApiFootball, Ratings(own: false, others).AddTo(Snapshot()).Detail.Ratings!.Source);
        Assert.Equal(RatingSource.ApiFootball, Ratings(own: true, others).AddTo(Snapshot(lineups: Lineups(Outline))).Detail.Ratings!.Source);
    }

    [Fact]
    public void Of_a_match_that_is_over_somebody_elses_do_not_get_old()
    {
        var others = new Others { Given = Given(("h2", 7.4m)) with { UpdatedAtUtc = Kickoff.AddHours(-9) } };

        Assert.Equal(RatingSource.ApiFootball, Ratings(own: true, others).AddTo(Snapshot(MatchStatus.Finished)).Detail.Ratings!.Source);
    }

    /// <summary>The other site has counted passes and tackles but hasn't rated anybody.</summary>
    [Fact]
    public void Ours_can_be_worked_out_from_statistics_that_came_without_a_rating()
    {
        var others = new Others { Given = Given([.. Everybody().Select(id => (id, 0m))]) };
        others.Given = others.Given with { ByPlayer = others.Given.ByPlayer.ToDictionary(p => p.Key, p => new PlayerRating(null, [], Stats: Quiet)) };

        var rated = Ratings(own: true, others).AddTo(Snapshot(lineups: Lineups(Outline))).Detail;

        Assert.Equal((RatingSource.CanliSkor, true), (rated.Ratings!.Source, rated.Ratings.HasAny));
        Assert.Null(rated.NoRatings);
        Assert.All(rated.Lineups!.Home.Rows.SelectMany(row => row), player => Assert.Equal(RatingSource.ApiFootball, player.StatsFrom));
    }

    [Theory]
    [InlineData(MatchStatus.Scheduled, null, true, null)]
    [InlineData(MatchStatus.Live, "7'", true, NoRatingsReason.TooEarly)]
    [InlineData(MatchStatus.Live, "40'", true, NoRatingsReason.Loading)]
    [InlineData(MatchStatus.Live, "40'", false, NoRatingsReason.NoStatistics)]
    [InlineData(MatchStatus.Finished, "FT", false, NoRatingsReason.NoStatistics)]
    public void Without_any_rating_a_match_says_why(MatchStatus status, string? clock, bool isLoading, NoRatingsReason? reason)
    {
        var outline = Snapshot(status, clock ?? "", lineups: Lineups(Outline));

        Assert.Equal(reason, Ratings(own: true).AddTo(outline, isLoading).Detail.NoRatings);
        Assert.Null(Ratings(own: false).AddTo(outline, isLoading).Detail.NoRatings);
        Assert.Null(Ratings(own: true).AddTo(Snapshot(status, clock ?? ""), isLoading).Detail.NoRatings);
    }

    [Fact]
    public void Their_statistics_fill_in_for_a_match_known_in_outline_only()
    {
        var theirs = Quiet with { TotalPasses = 51, AccuratePasses = 40, Goals = 9 };
        var others = new Others { Given = Given(("h2", 7.4m), ("h3", 7m)) };
        others.Given = others.Given with { ByPlayer = others.Given.ByPlayer.ToDictionary(p => p.Key, p => p.Value with { Stats = theirs }) };
        var lineups = Lineups(Outline with { Goals = 1 }).With("h3", player => player with { Stats = Quiet });

        var players = Ratings(own: false, others).AddTo(Snapshot(lineups: lineups)).Detail.Lineups!.Home.Rows.SelectMany(row => row).ToDictionary(player => player.Id);

        // The goals are the match's own, which are newer.
        Assert.Equal((51, 1, RatingSource.ApiFootball), (players["h2"].Stats.TotalPasses, players["h2"].Stats.Goals, players["h2"].StatsFrom));
        Assert.Equal((40, null), (players["h3"].Stats.TotalPasses, players["h3"].StatsFrom));
        Assert.Equal((null, null), (players["h4"].Stats.TotalPasses, players["h4"].StatsFrom));
    }

    [Fact]
    public void The_history_is_what_was_shown_and_late_answers_do_not_disturb_it()
    {
        var ratings = Ratings(own: true);
        IReadOnlyList<RatingPoint> At(int minute, int goals)
        {
            var stats = Quiet with { Goals = goals, ShotsOnTarget = goals };
            var snapshot = Snapshot(clock: $"{minute}'", after: TimeSpan.FromMinutes(minute), lineups: Lineups().With("h7", player => player with { Stats = stats }));
            return ratings.AddTo(snapshot).Detail.Ratings!.ByPlayer["h7"].History;
        }

        Assert.Equal([(20, 6.5m)], Points(At(20, 0)));
        Assert.Equal([(20, 6.5m)], Points(At(30, 0)));
        Assert.Equal([(20, 6.5m), (40, 7.6m)], Points(At(40, 1)));

        // A page that asked at minute 30 and gets its answer now.
        Assert.Equal([(20, 6.5m), (40, 7.6m)], Points(At(30, 0)));

        // VAR takes the goal back in the same minute: it never counted.
        Assert.Equal([(20, 6.5m), (40, 6.5m)], Points(At(40, 0)));
    }

    [Fact]
    public void An_old_match_has_ratings_but_no_history_made_up_for_it()
    {
        var rated = Ratings(own: true).AddTo(Snapshot(MatchStatus.Finished, "FT", after: TimeSpan.FromDays(1))).Detail.Ratings!;

        Assert.True(rated.IsFinal);
        Assert.All(rated.ByPlayer.Values, rating => Assert.Empty(rating.History));
    }

    [Fact]
    public void Ours_are_final_only_some_time_after_the_whistle()
    {
        var ratings = Ratings(own: true);
        bool IsFinal(MatchStatus status, double hours) => ratings.AddTo(Snapshot(status, after: TimeSpan.FromHours(hours))).Detail.Ratings!.IsFinal;

        Assert.False(IsFinal(MatchStatus.Live, 1));
        Assert.False(IsFinal(MatchStatus.Finished, 2));
        Assert.True(IsFinal(MatchStatus.Finished, 3));
        // Interrupted for hours, and still being played.
        Assert.False(IsFinal(MatchStatus.Live, 4));
    }

    [Fact]
    public void Penalties_are_told_by_the_events()
    {
        var scorer = Lineups().With("h10", player => player with { Stats = Quiet with { Goals = 1, ShotsOnTarget = 1 } });
        decimal? Rate(MatchEventType type) => Ratings(own: true)
            .AddTo(Snapshot(lineups: scorer, events: new MatchEvent(type, "12'", TeamSide.Home, "h10", null, "h10"))).Detail.Ratings!.ByPlayer["h10"].Value;

        Assert.Equal(0.5m, Rate(MatchEventType.Goal) - Rate(MatchEventType.PenaltyGoal));
    }

    [Fact]
    public void The_best_player_is_named_once_the_match_is_over()
    {
        var others = new Others { Given = Given([.. Everybody().Select(id => (id, id == "a7" ? 8.1m : 6.8m))]) };
        string? Best(MatchStatus status) => Ratings(own: false, others).AddTo(Snapshot(status)).Detail.Ratings!.BestPlayerId;

        Assert.Null(Best(MatchStatus.Live));
        Assert.Equal("a7", Best(MatchStatus.Finished));
    }

    [Fact]
    public void Nobody_is_the_best_of_a_match_where_many_are_not_rated()
    {
        // All of one team, and eight of eleven of the other.
        Assert.Null(Best([.. Everybody().Except(["a1", "a2", "a3"])]));
        Assert.Equal("h1", Best([.. Everybody().Except(["a1", "a2"])]));

        static string? Best(string[] rated) => BestPlayer.Of(
            Snapshot(MatchStatus.Finished).Detail, rated.ToDictionary(id => id, id => new PlayerRating(id == "h1" ? 9m : 6m, [])));
    }

    [Fact]
    public void Between_equals_goals_and_then_assists_decide_and_otherwise_nobody_does()
    {
        var equal = Everybody().ToDictionary(id => id, id => new PlayerRating(id is "h7" or "a7" ? 8m : 6m, []));
        string? Best(MatchLineups lineups) => BestPlayer.Of(Snapshot(MatchStatus.Finished, lineups: lineups).Detail, equal);

        Assert.Null(Best(Lineups()));
        Assert.Equal("a7", Best(Lineups().With("a7", player => player with { Stats = Quiet with { Assists = 1 } })));
        Assert.Equal("h7", Best(Lineups()
            .With("a7", player => player with { Stats = Quiet with { Assists = 1 } })
            .With("h7", player => player with { Stats = Quiet with { Goals = 1 } })));
    }

    [Fact]
    public void A_late_substitute_is_not_the_best_of_the_match()
    {
        var ratings = Everybody().Append("h12").ToDictionary(id => id, id => new PlayerRating(id switch { "h12" => 9m, "h7" => 7m, _ => 6m }, []));
        var lineups = Lineups().With("h12", player => player with { MinutesPlayed = 20 });

        Assert.Equal("h7", BestPlayer.Of(Snapshot(MatchStatus.Finished, lineups: lineups).Detail, ratings));
    }

    [Fact]
    public void A_history_stays_short()
    {
        IReadOnlyList<RatingPoint> history = [];
        for (var minute = 1; minute <= 120; minute++)
        {
            history = RatingHistory.Add(history, minute, 6 + (minute % 7 * 0.1m));
        }

        Assert.InRange(history.Count, 30, 41);
        Assert.Equal((120, 6.1m), (history[^1].Minute, history[^1].Value));
        Assert.All(history.Zip(history.Skip(1)).SkipLast(1), pair => Assert.True(pair.Second.Minute - pair.First.Minute >= RatingHistory.MinutesBetween));
    }

    private static IEnumerable<string> Everybody() => Enumerable.Range(1, 11).SelectMany(n => new[] { $"h{n}", $"a{n}" });

    private static IEnumerable<(int Minute, decimal Value)> Points(IEnumerable<RatingPoint> history) => history.Select(point => (point.Minute, point.Value));

    private static MatchRatings Given(params (string Id, decimal Value)[] ratings) => new(
        "eng.1", "1", RatingSource.ApiFootball, Kickoff.AddMinutes(55), false, ratings.ToDictionary(r => r.Id, r => new PlayerRating(r.Value, [new RatingPoint(12, r.Value)])));

    private PlayerRatings Ratings(bool own, IMatchRatings? others = null) =>
        new(Microsoft.Extensions.Options.Options.Create(new PlayerRatingOptions { Own = own }), _time, others);

    private sealed class Others : IMatchRatings
    {
        public MatchRatings? Given { get; set; }

        public Task<IReadOnlyList<(string LeagueCode, string MatchId)>> RefreshAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Nobody's page may ask the source.");

        public MatchRatings? Get(string leagueCode, string matchId) => (leagueCode, matchId) == ("eng.1", "1") ? Given : null;
    }
}
