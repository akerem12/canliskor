using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using static CanliSkor.Core.Tests.Services.RatedMatch;

namespace CanliSkor.Core.Tests.Services;

public class CanliSkorRatingTests
{
    [Fact]
    public void Whoever_did_not_play_has_no_rating_at_all()
    {
        Assert.Null(CanliSkorRating.Rate(Player(position: null, stats: Outline, minutes: null)));
    }

    /// <summary>
    /// A league covered in outline: goals, shots and cards, and nothing else. Too little for a rating, so the goal is told as
    /// what it is. The same for somebody who has only just come on.
    /// </summary>
    [Theory]
    [InlineData(false, 90)]
    [InlineData(true, 14)]
    public void With_too_little_to_go_by_there_are_contributions_but_no_rating(bool inDetail, int minutes)
    {
        var stats = (inDetail ? Quiet : Outline) with { Goals = 1, Assists = 1, Shots = 4, ShotsOnTarget = 3, YellowCards = 1 };

        var rating = CanliSkorRating.Rate(Player(stats: stats, minutes: minutes))!;

        Assert.Null(rating.Value);
        Assert.Equal([new(RatingPartKind.Goals, 1.8m), new(RatingPartKind.Discipline, -0.2m)], rating.Parts!);
    }

    [Fact]
    public void A_player_whose_position_is_unknown_has_no_rating()
    {
        Assert.Null(CanliSkorRating.Rate(Player(position: null))!.Value);
    }

    /// <summary>Everything this player has no number for is left out, neither praised nor held against them.</summary>
    [Fact]
    public void What_is_not_known_counts_neither_for_nor_against()
    {
        var rating = CanliSkorRating.Rate(Player())!;

        Assert.Equal([RatingPartKind.Passing, RatingPartKind.GoalsConceded], rating.Parts!.Select(part => part.Kind));
        Assert.Equal(6.5m, rating.Value);

        // Duels that are known to have been lost do count; the same line without the numbers doesn't.
        Assert.True(CanliSkorRating.Rate(Player(stats: Quiet with { DuelsWon = 1, DuelsLost = 7 }))!.Value < rating.Value);
        Assert.Equal(rating.Value, CanliSkorRating.Rate(Player(stats: Quiet with { DuelsWon = null, DuelsLost = 7 }))!.Value);
    }

    [Fact]
    public void Passes_that_are_missing_are_not_taken_for_none()
    {
        Assert.Null(CanliSkorRating.Rate(Player(stats: Quiet with { TotalPasses = null, AccuratePasses = null }))!.Value);
        Assert.Null(CanliSkorRating.Rate(Player(stats: Quiet with { AccuratePasses = null }))!.Value);
        Assert.Null(CanliSkorRating.Rate(Player(stats: Quiet with { TotalTackles = null }))!.Value);
    }

    [Fact]
    public void The_parts_add_up_to_the_rating()
    {
        var stats = Quiet with
        {
            Goals = 1, Shots = 4, ShotsOnTarget = 3, KeyPasses = 3, AccuratePasses = 38, TacklesWon = 2, Interceptions = 1, BallRecoveries = 5,
            DuelsWon = 7, DuelsLost = 4, YellowCards = 1, FoulsCommitted = 2,
        };

        var rating = CanliSkorRating.Rate(Player(stats: stats))!;

        Assert.Equal(Math.Round(CanliSkorRating.Start + rating.Parts!.Sum(part => part.Value), 1, MidpointRounding.AwayFromZero), rating.Value);
        Assert.Equal(rating.Parts!.Select(part => part.Kind).Order(), rating.Parts!.Select(part => part.Kind));
    }

    [Fact]
    public void A_goal_is_not_rewarded_again_as_a_shot_a_pass_or_a_chance()
    {
        Assert.Equal([RatingPartKind.Goals], Kinds(Outline with { Goals = 1, Shots = 1, ShotsOnTarget = 1 }));
        Assert.Equal([RatingPartKind.Goals], Kinds(Outline with { Assists = 1, KeyPasses = 1, BigChancesCreated = 1 }));
        Assert.Equal([RatingPartKind.Goals], Kinds(Outline with { BigChancesMissed = 1, PenaltiesMissed = 1 }));

        IEnumerable<RatingPartKind> Kinds(PlayerMatchStats stats) => CanliSkorRating
            .Rate(Player(stats: stats with { TotalPasses = 40, AccuratePasses = 34, TotalTackles = 0 }))!
            .Parts!.Select(part => part.Kind).Where(kind => kind is not (RatingPartKind.GoalsConceded or RatingPartKind.Passing));
    }

    /// <summary>
    /// The Süper Lig has tackles and clearances but no interceptions, blocks and recoveries. Somebody who does an ordinary
    /// day's work there gets about what they would get where everything is counted.
    /// </summary>
    [Fact]
    public void Where_fewer_kinds_of_defending_are_counted_less_is_needed_for_the_same()
    {
        var everything = Quiet with { TotalTackles = 2, TacklesWon = 1, Interceptions = 1, BlockedShots = 0, BallRecoveries = 4, Clearances = 3 };
        var some = everything with { Interceptions = null, BlockedShots = null, BallRecoveries = null };

        Assert.InRange(Defending(some) - Defending(everything), -0.1m, 0.1m);
        // Counted and none: that does say something.
        Assert.True(Defending(some with { Interceptions = 0, BlockedShots = 0, BallRecoveries = 0 }) < Defending(some));

        decimal Defending(PlayerMatchStats stats) => Part(CanliSkorRating.Rate(Player(stats: stats)), RatingPartKind.Defending);
    }

    [Fact]
    public void Somebody_much_of_the_game_goes_through_is_told_from_somebody_who_hardly_saw_the_ball()
    {
        decimal Passing(int total, int accurate) => Part(CanliSkorRating.Rate(Player(stats: Quiet with { TotalPasses = total, AccuratePasses = accurate })), RatingPartKind.Passing);

        Assert.True(Passing(80, 70) > Passing(20, 17));
        // Losing half of them is worse than having fewer.
        Assert.True(Passing(40, 20) < Passing(25, 22));
    }

    [Fact]
    public void A_penalty_counts_half_a_goal_and_only_once()
    {
        var goal = Quiet with { Goals = 1, Shots = 1, ShotsOnTarget = 1 };

        var fromPlay = Goals(CanliSkorRating.Rate(Player(stats: goal)));
        var penalty = Goals(CanliSkorRating.Rate(Player(stats: goal), penaltyGoals: 1));

        Assert.Equal(fromPlay / 2, penalty);
        // More penalties in the events than goals in the statistics: one of them is late.
        Assert.Equal(penalty, Goals(CanliSkorRating.Rate(Player(stats: goal), penaltyGoals: 2)));
        // Told by both the statistics and the events.
        Assert.Equal(
            CanliSkorRating.Rate(Player(stats: Quiet with { PenaltiesMissed = 1 }))!.Value,
            CanliSkorRating.Rate(Player(stats: Quiet with { PenaltiesMissed = 1 }), penaltiesMissed: 1)!.Value);
    }

    [Fact]
    public void More_of_the_same_adds_less_each_time()
    {
        var goals = Enumerable.Range(0, 5).Select(n => Goals(CanliSkorRating.Rate(Player(stats: Quiet with { Goals = n, ShotsOnTarget = n })))).ToList();
        var steps = goals.Zip(goals.Skip(1), (before, after) => after - before).ToList();

        Assert.All(steps, step => Assert.True(step > 0));
        Assert.All(steps.Zip(steps.Skip(1)), pair => Assert.True(pair.Second < pair.First));
    }

    /// <summary>The numbers are those of the whole match so far, not what has been added since the last time.</summary>
    [Fact]
    public void The_same_numbers_again_give_the_same_rating_and_a_goal_taken_back_is_gone()
    {
        var before = Player(stats: Quiet with { Shots = 1, ShotsOnTarget = 0 });
        var scored = Player(stats: Quiet with { Shots = 1, ShotsOnTarget = 1, Goals = 1 });

        Assert.Equal(CanliSkorRating.Rate(scored)!.Value, CanliSkorRating.Rate(scored)!.Value);
        Assert.True(CanliSkorRating.Rate(scored)!.Value > CanliSkorRating.Rate(before)!.Value);
        Assert.Equal(CanliSkorRating.Rate(Player(stats: Quiet with { Shots = 1 }))!.Value, CanliSkorRating.Rate(before)!.Value);
    }

    [Fact]
    public void What_counts_depends_on_the_position()
    {
        decimal Conceding(PlayerPosition position) => Part(CanliSkorRating.Rate(Player(position: position, stats: Quiet with { GoalsConceded = 3 })), RatingPartKind.GoalsConceded);

        Assert.True(Conceding(PlayerPosition.Goalkeeper) < Conceding(PlayerPosition.Defender));
        Assert.True(Conceding(PlayerPosition.Defender) < Conceding(PlayerPosition.Midfielder));
        Assert.Equal(0, Conceding(PlayerPosition.Forward));

        var saves = Quiet with { Saves = 6, BigChanceSaves = 2, GoalsPrevented = 1.2 };
        Assert.True(CanliSkorRating.Rate(Player(position: PlayerPosition.Goalkeeper, stats: saves))!.Value >= 7);

        // A clean sheet takes the match to be earned.
        decimal CleanSheet(int minutes) => Part(CanliSkorRating.Rate(Player(position: PlayerPosition.Defender, stats: Quiet with { GoalsConceded = 0 }, minutes: minutes)), RatingPartKind.GoalsConceded);
        Assert.Equal((0.3m, 0.15m), (CleanSheet(90), CleanSheet(45)));
    }

    [Fact]
    public void A_red_card_counts_once_whether_or_not_it_was_a_second_yellow()
    {
        Assert.Equal(
            CanliSkorRating.Rate(Player(stats: Quiet with { RedCards = 1 }))!.Value,
            CanliSkorRating.Rate(Player(stats: Quiet with { RedCards = 1, YellowCards = 2 }))!.Value);
    }

    [Fact]
    public void Whatever_the_numbers_are_it_stays_between_1_and_10()
    {
        var random = new Random(7);
        int Any() => random.Next(4) == 0 ? random.Next(200) : random.Next(6);
        int? Maybe() => random.Next(3) == 0 ? null : Any();

        for (var i = 0; i < 5_000; i++)
        {
            var stats = new PlayerMatchStats(Any(), Any(), Any(), Any(), Any(), Any(), Any(), Any(), Any(), Any(), Any(), Any())
            {
                TotalPasses = Any() + 1, AccuratePasses = Any(), TotalTackles = Any(), KeyPasses = Maybe(), BigChancesCreated = Maybe(), BigChancesMissed = Maybe(),
                PenaltiesMissed = Maybe(), SuccessfulDribbles = Maybe(), TotalDribbles = Maybe(), ShotsOnPost = Maybe(), TacklesWon = Maybe(), Interceptions = Maybe(),
                Clearances = Maybe(), BlockedShots = Maybe(), BallRecoveries = Maybe(), DuelsWon = Maybe(), DuelsLost = Maybe(), PenaltiesConceded = Maybe(),
                BigChanceSaves = Maybe(), PenaltiesSaved = Maybe(), GoalsPrevented = random.NextDouble() * 20 - 10, HighClaims = Maybe(),
            };
            var player = Player(position: (PlayerPosition)random.Next(4), stats: stats, minutes: random.Next(15, 121));

            Assert.InRange(CanliSkorRating.Rate(player, random.Next(5), random.Next(3))!.Value!.Value, 1, 10);
        }
    }

    /// <summary>If this fails, what comes out has changed: raise <see cref="CanliSkorRating.Version"/> along with it.</summary>
    [Fact]
    public void Version_2_is_what_it_was()
    {
        var forward = Quiet with
        {
            Goals = 1, Assists = 1, Shots = 6, ShotsOnTarget = 4, KeyPasses = 3, BigChancesCreated = 2, BigChancesMissed = 1, SuccessfulDribbles = 3, TotalDribbles = 5,
            TotalPasses = 28, AccuratePasses = 21, TacklesWon = 1, BallRecoveries = 3, DuelsWon = 8, DuelsLost = 6, FoulsSuffered = 2,
        };
        var defender = Quiet with { TotalPasses = 61, AccuratePasses = 49, TacklesWon = 1, Clearances = 6, BlockedShots = 1, DuelsWon = 3, DuelsLost = 6, YellowCards = 1, FoulsCommitted = 3, GoalsConceded = 3 };
        var goalkeeper = Quiet with { TotalPasses = 25, AccuratePasses = 14, Saves = 5, BigChanceSaves = 1, GoalsPrevented = 0.7, GoalsConceded = 0 };

        Assert.Equal("2", CanliSkorRating.Version);
        Assert.Equal(
            [9.3m, 6.1m, 7.9m],
            new[] { Player(position: PlayerPosition.Forward, stats: forward), Player(position: PlayerPosition.Defender, stats: defender), Player(position: PlayerPosition.Goalkeeper, stats: goalkeeper) }
                .Select(player => CanliSkorRating.Rate(player)!.Value!.Value));
    }

    private static decimal Goals(PlayerRating? rating) => Part(rating, RatingPartKind.Goals);

    private static decimal Part(PlayerRating? rating, RatingPartKind kind) => rating!.Parts!.FirstOrDefault(part => part.Kind == kind)?.Value ?? 0;
}
