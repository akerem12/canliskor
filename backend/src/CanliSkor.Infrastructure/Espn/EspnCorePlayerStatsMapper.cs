using System.Text.Json;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>Merges rich Opta-level per-player statistics from ESPN's Core API into <see cref="PlayerMatchStats"/>.</summary>
internal static class EspnCorePlayerStatsMapper
{
    public static PlayerMatchStats Merge(PlayerMatchStats existing, JsonElement root)
    {
        if (!root.TryGetProperty("splits", out var splits)
            || !splits.TryGetProperty("categories", out var categories)
            || categories.ValueKind != JsonValueKind.Array)
        {
            return existing;
        }

        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in categories.EnumerateArray())
        {
            if (!category.TryGetProperty("stats", out var stats) || stats.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var stat in stats.EnumerateArray())
            {
                if (stat.TryGetProperty("name", out var nameEl)
                    && nameEl.GetString() is { Length: > 0 } name
                    && stat.TryGetProperty("value", out var valEl)
                    && valEl.ValueKind == JsonValueKind.Number)
                {
                    map[name] = valEl.GetDouble();
                }
            }
        }

        if (map.Count == 0)
        {
            return existing;
        }

        double Get(string key) => map.TryGetValue(key, out var v) ? v : 0;
        int? IntWhenTracked(string key, params string[] pairedTotals)
        {
            if (!map.TryGetValue(key, out var v))
            {
                return null;
            }

            if (v > 0)
            {
                return (int)Math.Round(v);
            }

            foreach (var paired in pairedTotals)
            {
                if (Get(paired) > 0)
                {
                    return 0;
                }
            }

            return null;
        }

        var totalPassesRaw = Get("totalPasses");
        var hasPasses = totalPassesRaw > 0;
        var accuratePasses = hasPasses && map.TryGetValue("accuratePasses", out var ap) ? (int?)Math.Round(ap) : null;
        var totalPasses = hasPasses ? (int?)Math.Round(totalPassesRaw) : null;

        var hasXgot = Get("expectedGoalsOnTargetConceded") > 0;
        var hasXg = Get("expectedGoals") > 0 || Get("expectedAssists") > 0 || Get("expectedGoalsConceded") > 0 || hasXgot;

        var expectedGoals = hasXg && map.TryGetValue("expectedGoals", out var xg) ? (double?)Math.Round(xg, 2) : null;
        var expectedAssists = hasXg && map.TryGetValue("expectedAssists", out var xa) ? (double?)Math.Round(xa, 2) : null;
        var goalsPrevented = hasXgot && map.TryGetValue("goalsPrevented", out var gp) ? (double?)Math.Round(gp, 2) : null;

        var hasAnyDefense = hasPasses
            || Get("effectiveTackles") > 0
            || Get("totalTackles") > 0
            || Get("totalClearance") > 0
            || Get("outfielderBlock") > 0
            || Get("blockedShots") > 0;

        int? tacklesWon = hasAnyDefense && map.TryGetValue("effectiveTackles", out var tw) ? (int)Math.Round(tw) : null;
        int? totalTackles = hasAnyDefense && map.TryGetValue("totalTackles", out var tt) ? (int)Math.Round(tt) : null;
        int? clearances = hasAnyDefense && map.TryGetValue("totalClearance", out var cl) ? (int)Math.Round(cl) : null;
        int? blockedShots = null;
        if (hasAnyDefense && (map.ContainsKey("outfielderBlock") || map.ContainsKey("blockedShots")))
        {
            blockedShots = (int)Math.Round(Math.Max(Get("outfielderBlock"), Get("blockedShots")));
        }

        return existing with
        {
            AccuratePasses = accuratePasses,
            TotalPasses = totalPasses,
            KeyPasses = IntWhenTracked("shotAssists"),
            BigChancesCreated = IntWhenTracked("bigChanceCreated"),
            AccurateLongBalls = IntWhenTracked("accurateLongBalls", "totalLongBalls"),
            AccurateCrosses = IntWhenTracked("accurateCrosses", "totalCrosses"),
            ExpectedGoals = expectedGoals,
            ExpectedAssists = expectedAssists,
            BigChancesMissed = IntWhenTracked("bigChanceMissed"),
            PenaltiesMissed = IntWhenTracked("penaltyKicksMissed", "penaltyKickShots"),
            SuccessfulDribbles = IntWhenTracked("wonContest", "totalContest"),
            TotalDribbles = IntWhenTracked("totalContest"),
            ShotsOnPost = IntWhenTracked("shotsOnPost"),
            TacklesWon = tacklesWon,
            TotalTackles = totalTackles,
            Interceptions = IntWhenTracked("interceptions"),
            Clearances = clearances,
            BlockedShots = blockedShots,
            BallRecoveries = IntWhenTracked("ballRecovery"),
            DuelsWon = IntWhenTracked("duelsWon", "duels"),
            DuelsLost = IntWhenTracked("duelsLost", "duels"),
            PenaltiesConceded = IntWhenTracked("penaltyKickConceded"),
            BigChanceSaves = IntWhenTracked("bigChanceSaves"),
            PenaltiesSaved = IntWhenTracked("penaltyKicksSaved", "penaltyKicksFaced"),
            GoalsPrevented = goalsPrevented,
            HighClaims = IntWhenTracked("goodHighClaim"),
        };
    }
}
