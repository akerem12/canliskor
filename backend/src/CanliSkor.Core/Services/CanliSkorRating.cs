using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// Our own rating, 1 to 10, for matches nobody else's rating is there for. Everybody starts at 6; what is known about a
/// player's match adds to it or takes from it, and every part can be shown.
/// <para>
/// It is worked out anew each time from the present numbers of the whole match, so nothing is counted twice when they
/// come again, and a goal VAR takes back is gone from it too. A number that is missing is never taken for a zero: it
/// counts neither for nor against the player, and without the ones a rating can't do without there is none.
/// </para>
/// <para>
/// Experimental. The weights are ours, set so that positions, playing times and leagues come out alike, and compared with
/// somebody else's ratings of the same players in three matches (December 2026; see README). That is a check of the
/// balance, not proof that the rating is right.
/// </para>
/// </summary>
public static class CanliSkorRating
{
    /// <summary>To be raised with every change to what comes out.</summary>
    public const string Version = "2";

    public const decimal Start = 6.0m;

    /// <summary>In fewer minutes there is too little to go by.</summary>
    public const int FewestMinutes = 15;

    /// <param name="penaltyGoals">How many of the player's goals were penalties. They count half.</param>
    /// <param name="penaltiesMissed">From the match's events, for when the statistics don't say.</param>
    /// <returns>Null for whoever didn't play.</returns>
    public static PlayerRating? Rate(LineupPlayer player, int penaltyGoals = 0, int penaltiesMissed = 0)
    {
        if (player.MinutesPlayed is not { } minutes)
        {
            return null;
        }

        var stats = player.Stats;
        var missed = Math.Max(stats.PenaltiesMissed ?? 0, penaltiesMissed);
        if (minutes < FewestMinutes || player.Position is not { } position || !IsWellKnown(stats))
        {
            // What everybody saw still counts for something, but isn't a rating.
            var events = Parts(
                (RatingPartKind.Goals, Goals(stats, player.Position ?? PlayerPosition.Midfielder, penaltyGoals, missed)),
                (RatingPartKind.Discipline, Cards(stats)));
            return new PlayerRating(null, [], events);
        }

        var parts = Parts(
            (RatingPartKind.Goals, Goals(stats, position, penaltyGoals, missed)),
            (RatingPartKind.Chances, Chances(stats, missed)),
            (RatingPartKind.Passing, Passing(stats, position)),
            (RatingPartKind.Defending, Defending(stats, position)),
            (RatingPartKind.Goalkeeping, position == PlayerPosition.Goalkeeper ? Goalkeeping(stats) : 0),
            (RatingPartKind.GoalsConceded, Conceded(stats, position, minutes)),
            (RatingPartKind.Discipline, Cards(stats) + Fouls(stats)));
        var value = Math.Clamp(Start + parts.Sum(part => part.Value), 1, 10);
        return new PlayerRating(Math.Round(value, 1, MidpointRounding.AwayFromZero), [], parts);
    }

    /// <summary>
    /// Passes and tackles are counted wherever a match is covered in detail, and nowhere else. Goals, shots and cards alone
    /// would make every quiet match the same 6.
    /// </summary>
    private static bool IsWellKnown(PlayerMatchStats stats) => stats is { TotalPasses: > 0, AccuratePasses: not null, TotalTackles: not null };

    private static double Goals(PlayerMatchStats stats, PlayerPosition position, int penaltyGoals, int penaltiesMissed)
    {
        const double Keep = 0.85;
        var first = position switch
        {
            PlayerPosition.Forward => 1.0,
            PlayerPosition.Midfielder => 1.1,
            _ => 1.2,
        };
        var penalties = Math.Clamp(penaltyGoals, 0, stats.Goals);
        var fromPlay = stats.Goals - penalties;
        return Fading(fromPlay, first, Keep)
            + (Fading(penalties, first / 2, Keep) * Math.Pow(Keep, fromPlay))
            + Fading(stats.Assists, 0.7, Keep)
            - Fading(stats.OwnGoals, 0.8, Keep)
            - Fading(penaltiesMissed, 0.7, Keep);
    }

    /// <summary>A goal is a shot on target too, an assist a key pass and a big chance created, a missed penalty a big chance missed: each counts once.</summary>
    private static double Chances(PlayerMatchStats stats, int penaltiesMissed)
    {
        var bigChancesCreated = Math.Max(0, (stats.BigChancesCreated ?? 0) - stats.Assists);
        var otherKeyPasses = Math.Max(0, (stats.KeyPasses ?? 0) - stats.Assists - bigChancesCreated);
        var dribbles = stats.SuccessfulDribbles ?? 0;
        var dribblesLost = stats is { TotalDribbles: { } total, SuccessfulDribbles: not null } ? Math.Max(0, total - dribbles) : 0;
        return Fading(Math.Max(0, stats.ShotsOnTarget - stats.Goals), 0.15, 0.8)
            + Fading(Math.Max(0, stats.Shots - stats.ShotsOnTarget), 0.05, 0.8)
            + Fading(stats.ShotsOnPost ?? 0, 0.1, 0.8)
            + Fading(bigChancesCreated, 0.25, 0.8)
            + Fading(otherKeyPasses, 0.15, 0.85)
            + Fading(dribbles, 0.08, 0.9)
            - Fading(dribblesLost, 0.04, 0.9)
            - Fading(Math.Max(0, (stats.BigChancesMissed ?? 0) - penaltiesMissed), 0.25, 0.8);
    }

    /// <summary>
    /// How much of the game goes through a player, by the passes that arrive, and how sure they are against what is usual
    /// for the position.
    /// </summary>
    private static double Passing(PlayerMatchStats stats, PlayerPosition position)
    {
        var usual = position switch
        {
            PlayerPosition.Goalkeeper => 0.64,
            PlayerPosition.Defender => 0.87,
            PlayerPosition.Midfielder => 0.85,
            _ => 0.76,
        };
        double total = stats.TotalPasses!.Value;
        var accurate = Math.Min(total, stats.AccuratePasses!.Value);
        return (0.8 * (1 - Math.Exp(-accurate / 30))) + Math.Clamp(((accurate / total) - usual) * 2 * total / (total + 20), -0.35, 0.35);
    }

    private static double Defending(PlayerMatchStats stats, PlayerPosition position)
    {
        if (position == PlayerPosition.Goalkeeper)
        {
            return 0;
        }

        // What each kind is worth, and how much of an outfield player's work in a match it usually makes up. Where a kind
        // isn't counted, less is needed for the same: its absence is nobody's fault.
        (double? Done, double Share)[] kinds =
        [
            (stats.TacklesWon ?? (0.65 * stats.TotalTackles), 0.22),
            (stats.Interceptions, 0.2),
            (stats.BlockedShots, 0.1),
            (0.35 * stats.BallRecoveries, 0.32),
            (0.25 * stats.Clearances, 0.16),
        ];
        var known = kinds.Where(kind => kind.Done is not null).ToList();
        var share = known.Sum(kind => kind.Share);
        var duels = stats is { DuelsWon: { } won, DuelsLost: { } lost } ? Math.Clamp((won - lost) * 0.04, -0.3, 0.3) : 0;
        return (share > 0 ? 0.75 * (1 - Math.Exp(-known.Sum(kind => kind.Done!.Value) / (6 * share))) : 0) + duels;
    }

    private static double Goalkeeping(PlayerMatchStats stats) =>
        Fading(stats.Saves, 0.22, 0.9)
        + Fading(stats.BigChanceSaves ?? 0, 0.2, 0.8)
        + Fading(stats.PenaltiesSaved ?? 0, 0.8, 0.8)
        + Fading(stats.HighClaims ?? 0, 0.06, 0.9)
        + Math.Clamp((stats.GoalsPrevented ?? 0) * 0.3, -0.6, 0.6);

    private static double Conceded(PlayerMatchStats stats, PlayerPosition position, int minutes)
    {
        var (each, none) = position switch
        {
            PlayerPosition.Goalkeeper => (0.25, 0.4),
            PlayerPosition.Defender => (0.2, 0.3),
            PlayerPosition.Midfielder => (0.08, 0.1),
            _ => (0, 0),
        };
        return stats.GoalsConceded == 0 ? none * Math.Min(1, minutes / 90.0) : -Fading(stats.GoalsConceded, each, 0.85);
    }

    private static double Cards(PlayerMatchStats stats) => stats.RedCards > 0 ? -1.3 : -Fading(stats.YellowCards, 0.2, 1);

    private static double Fouls(PlayerMatchStats stats) =>
        Fading(stats.FoulsSuffered, 0.04, 0.85)
        - Fading(stats.FoulsCommitted, 0.05, 0.9)
        - Fading(stats.Offsides, 0.04, 0.85)
        - Fading(stats.PenaltiesConceded ?? 0, 0.6, 0.85);

    /// <summary>The first one counts in full, each further one a little less: the fifth tackle says less than the first.</summary>
    private static double Fading(int count, double first, double keep)
    {
        var sum = 0.0;
        for (var i = 0; i < Math.Min(count, 50); i++)
        {
            sum += first;
            first *= keep;
        }

        return sum;
    }

    private static List<RatingPart> Parts(params ReadOnlySpan<(RatingPartKind Kind, double Value)> values)
    {
        var parts = new List<RatingPart>(values.Length);
        foreach (var (kind, value) in values)
        {
            if (Math.Round((decimal)value, 2, MidpointRounding.AwayFromZero) is var rounded && rounded != 0)
            {
                parts.Add(new RatingPart(kind, rounded));
            }
        }

        return parts;
    }
}
