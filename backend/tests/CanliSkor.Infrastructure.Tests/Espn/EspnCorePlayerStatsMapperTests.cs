using System.Text.Json;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;

namespace CanliSkor.Infrastructure.Tests.Espn;

public class EspnCorePlayerStatsMapperTests
{
    private static readonly PlayerMatchStats Empty = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    [Fact]
    public void Merges_full_opta_stats_when_xg_and_xgot_are_tracked()
    {
        const string json = """
        {
          "splits": {
            "categories": [
              {
                "name": "defensive",
                "stats": [
                  { "name": "effectiveTackles", "value": 3.0 },
                  { "name": "totalTackles", "value": 4.0 },
                  { "name": "interceptions", "value": 2.0 },
                  { "name": "totalClearance", "value": 5.0 },
                  { "name": "outfielderBlock", "value": 1.0 },
                  { "name": "ballRecovery", "value": 7.0 }
                ]
              },
              {
                "name": "general",
                "stats": [
                  { "name": "duelsWon", "value": 8.0 },
                  { "name": "duelsLost", "value": 3.0 },
                  { "name": "duels", "value": 11.0 },
                  { "name": "wonContest", "value": 2.0 },
                  { "name": "totalContest", "value": 3.0 }
                ]
              },
              {
                "name": "goalKeeping",
                "stats": [
                  { "name": "expectedGoalsOnTargetConceded", "value": 1.85 },
                  { "name": "goalsPrevented", "value": 0.85 },
                  { "name": "bigChanceSaves", "value": 2.0 },
                  { "name": "goodHighClaim", "value": 1.0 }
                ]
              },
              {
                "name": "offensive",
                "stats": [
                  { "name": "accuratePasses", "value": 54.0 },
                  { "name": "totalPasses", "value": 62.0 },
                  { "name": "shotAssists", "value": 3.0 },
                  { "name": "bigChanceCreated", "value": 1.0 },
                  { "name": "bigChanceMissed", "value": 0.0 },
                  { "name": "expectedGoals", "value": 0.42 },
                  { "name": "expectedAssists", "value": 0.31 }
                ]
              }
            ]
          }
        }
        """;

        using var doc = JsonDocument.Parse(json);
        var baseline = Empty with { Goals = 1, Assists = 1 };
        var merged = EspnCorePlayerStatsMapper.Merge(baseline, doc.RootElement);

        // Existing core counts stay untouched.
        Assert.Equal(1, merged.Goals);
        Assert.Equal(1, merged.Assists);

        Assert.Equal(54, merged.AccuratePasses);
        Assert.Equal(62, merged.TotalPasses);
        Assert.Equal(3, merged.KeyPasses);
        Assert.Equal(1, merged.BigChancesCreated);
        Assert.Equal(0.42, merged.ExpectedGoals);
        Assert.Equal(0.31, merged.ExpectedAssists);
        Assert.Null(merged.BigChancesMissed);
        Assert.Equal(2, merged.SuccessfulDribbles);
        Assert.Equal(3, merged.TotalDribbles);
        Assert.Equal(3, merged.TacklesWon);
        Assert.Equal(4, merged.TotalTackles);
        Assert.Equal(2, merged.Interceptions);
        Assert.Equal(5, merged.Clearances);
        Assert.Equal(1, merged.BlockedShots);
        Assert.Equal(7, merged.BallRecoveries);
        Assert.Equal(8, merged.DuelsWon);
        Assert.Equal(3, merged.DuelsLost);
        Assert.Equal(2, merged.BigChanceSaves);
        Assert.Equal(1, merged.HighClaims);
        Assert.Equal(0.85, merged.GoalsPrevented);
    }

    [Fact]
    public void Skips_bogus_goals_prevented_and_xg_in_partial_opta_leagues()
    {
        const string json = """
        {
          "splits": {
            "categories": [
              {
                "name": "defensive",
                "stats": [
                  { "name": "effectiveTackles", "value": 1.0 },
                  { "name": "totalTackles", "value": 1.0 },
                  { "name": "totalClearance", "value": 6.0 },
                  { "name": "blockedShots", "value": 2.0 }
                ]
              },
              {
                "name": "goalKeeping",
                "stats": [
                  { "name": "expectedGoalsOnTargetConceded", "value": 0.0 },
                  { "name": "goalsPrevented", "value": -1.0 }
                ]
              },
              {
                "name": "offensive",
                "stats": [
                  { "name": "accuratePasses", "value": 54.0 },
                  { "name": "totalPasses", "value": 62.0 },
                  { "name": "expectedGoals", "value": 0.0 },
                  { "name": "expectedAssists", "value": 0.0 }
                ]
              }
            ]
          }
        }
        """;

        using var doc = JsonDocument.Parse(json);
        var merged = EspnCorePlayerStatsMapper.Merge(Empty with { GoalsConceded = 1 }, doc.RootElement);

        Assert.Equal(54, merged.AccuratePasses);
        Assert.Equal(62, merged.TotalPasses);
        Assert.Equal(1, merged.TacklesWon);
        Assert.Equal(6, merged.Clearances);

        // The player's own shots that were blocked, whatever the category says.
        Assert.Null(merged.BlockedShots);
        Assert.Null(merged.GoalsPrevented);
        Assert.Null(merged.ExpectedGoals);
        Assert.Null(merged.ExpectedAssists);
        Assert.Null(merged.KeyPasses);
        Assert.Null(merged.DuelsWon);
    }

    [Fact]
    public void A_count_nobody_in_the_match_has_is_unknown_and_one_that_anybody_has_is_a_zero_for_the_others()
    {
        var players = EspnCorePlayerStatsMapper.WithZeros(new Dictionary<string, PlayerMatchStats>
        {
            ["one"] = Empty with { TotalPasses = 40, AccuratePasses = 30, DuelsWon = 3 },
            ["other"] = Empty with { TotalPasses = 20, AccuratePasses = 10 },
            ["without numbers"] = Empty,
        });

        Assert.Equal(3, players["one"].DuelsWon);
        Assert.Equal(0, players["other"].DuelsWon);
        Assert.Null(players["without numbers"].DuelsWon);
        Assert.All(players.Values, stats => Assert.Null(stats.Interceptions));
    }
}
