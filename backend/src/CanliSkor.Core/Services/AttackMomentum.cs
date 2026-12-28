using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// CanlıSkor's own reckoning of which side is on top. What a team did in the last five minutes counts, the latest most;
/// each half starts anew. Everything in it was seen or written down with its minute: totals without one never are.
/// The page explains it in the same words, so a change here belongs there too, and needs a new <see cref="Version"/>.
/// </summary>
public static class AttackMomentum
{
    public const string Version = "1";

    /// <summary>Minutes until an action no longer counts. It loses the same part of its weight with each.</summary>
    public const int FadesIn = 5;

    /// <summary>
    /// Within one minute a side's best action counts in full and the others half: a shot, its rebound and the corner that
    /// comes of it are one attack.
    /// </summary>
    public const double SameAttack = 0.5;

    /// <summary>So many percent of the ball beyond an even half are worth one point: 70 of 100.</summary>
    private const double PossessionPerPoint = 20;

    private const double MostForPossession = 1.5;

    /// <summary>A share of the ball over less than this says nothing.</summary>
    private const int ShortestPossession = 3;

    /// <returns>
    /// Null before kickoff, for a match that wasn't played, and if it isn't known when anything happened in it.
    /// </returns>
    public static MatchMomentum? Of(MatchDetail detail, MatchTimeline? timeline)
    {
        var match = detail.Match;
        if (timeline is null || !(match.Status.IsInPlay() || match.Status == MatchStatus.Finished))
        {
            return null;
        }

        var spans = timeline.Seen.Select(span => (From: MatchClock.Parse(span.From), To: MatchClock.Parse(span.To))).ToList();
        var clocks = timeline.Actions.Select(a => a.Clock).Concat(detail.Events.Select(e => e.Clock)).Select(MatchClock.Parse)
            .Concat(spans.SelectMany(span => new[] { span.From, span.To }))
            .OfType<MatchClock>()
            .ToList();
        // The clock of the break is the 45th minute, without what was added.
        MatchClock? now = match.Status switch
        {
            MatchStatus.HalfTime => new MatchClock(45, 0),
            MatchStatus.Live => MatchClock.Parse(match.Clock) ?? new MatchClock(0, 0),
            _ => null,
        };

        // The scoreboard is a little behind the match's own clock at times; that is no gap yet.
        if (timeline.Source == TimelineSource.Observed && spans.LastOrDefault().To is { } lastSeen && now?.Since(lastSeen) is > 0 and <= 2)
        {
            now = lastSeen;
        }

        var lengths = Lengths(clocks, now);
        var actions = timeline.Actions.Select(action => (Action: action, At: MatchClock.Parse(action.Clock))).Where(a => a.At is not null).ToList();
        var ball = Ball(timeline.Possession ?? [], lengths);
        var halves = new List<MomentumHalf>();
        for (var i = 0; i < lengths.Count; i++)
        {
            var half = MatchClock.Halves[i];
            var home = new double?[lengths[i]];
            var away = new double?[lengths[i]];
            for (var into = 1; into <= lengths[i]; into++)
            {
                var clock = half.At(into);
                if (timeline.Source == TimelineSource.Observed && !spans.Exists(span => span.From <= clock && clock <= span.To))
                {
                    continue;
                }

                var share = ball(i, into);
                home[into - 1] = Round(ValueOf(TeamSide.Home) + Math.Max(0, share));
                away[into - 1] = Round(ValueOf(TeamSide.Away) + Math.Max(0, -share));

                double ValueOf(TeamSide side) => actions
                    .Where(a => a.Action.Side == side && clock.Since(a.At!.Value) is >= 0 and < FadesIn)
                    .GroupBy(a => clock.Since(a.At!.Value)!.Value, a => WeightOf(a.Action))
                    .Sum(minute => (minute.Max() + SameAttack * (minute.Sum() - minute.Max())) * (1 - (double)minute.Key / FadesIn));
            }

            halves.Add(new MomentumHalf(half.After, half.Regular, home, away));
        }

        return new MatchMomentum(timeline.Source, halves, timeline.Actions, HasPossession: timeline.Possession is { Count: > 1 });
    }

    /// <summary>
    /// A goal counts instead of the shot it came from, and a penalty is a shot like any other. From inside the penalty
    /// area is worth more, where it is known.
    /// </summary>
    public static double WeightOf(MatchAction action) => action.Type switch
    {
        MatchActionType.Goal => 4,
        MatchActionType.ShotOnTarget or MatchActionType.ShotOnWoodwork => 3,
        MatchActionType.Corner => 1,
        _ => 1.5,
    } + (action.IsInBox == true ? 0.5 : 0);

    /// <summary>How many minutes each half has, or has had so far.</summary>
    private static List<int> Lengths(List<MatchClock> clocks, MatchClock? now)
    {
        var known = now is { } current ? [.. clocks, current] : clocks;
        var latestHalf = known.Count == 0 ? 0 : known.Max(clock => clock.Half);
        // A match that is over had two halves at least, whatever is known of them.
        var last = now is null ? Math.Max(1, latestHalf) : latestHalf;
        return
        [
            .. Enumerable.Range(0, last + 1).Select(half =>
            {
                var latest = known.Where(clock => clock.Half == half).Select(clock => clock.Into).DefaultIfEmpty(0).Max();
                return now is not null && half == last && now != new MatchClock(45, 0) ? latest : Math.Max(MatchClock.Halves[half].Regular, latest);
            }),
        ];
    }

    /// <summary>
    /// What the ball is worth at a minute, positive for the home side. The source says how much each side has had of it
    /// since kickoff; the share of the last minutes is what that has changed by since.
    /// </summary>
    private static Func<int, int, double> Ball(IReadOnlyList<PossessionPoint> possession, List<int> lengths)
    {
        // Minutes played until then, added time included.
        int Played(int half, int into) => lengths.Take(half).Sum() + into;
        var points = possession
            .Select(point => (At: MatchClock.Parse(point.Clock), point.Home))
            .Where(point => point.At is { } at && at.Half < lengths.Count)
            .Select(point => (Played: Played(point.At!.Value.Half, point.At.Value.Into), point.Home))
            .ToList();

        return (half, into) =>
        {
            var until = Played(half, into);
            var since = Math.Max(Played(half, 0), until - FadesIn);
            var now = points.FindLast(point => point.Played <= until && point.Played >= until - 1);
            var before = since == 0 ? (Played: 0, Home: 0) : points.FindLast(point => point.Played <= since && point.Played >= since - 2);
            if (now.Played - before.Played < ShortestPossession || (since > 0 && before.Played == 0))
            {
                return 0;
            }

            var share = (now.Home * now.Played - before.Home * before.Played) / (now.Played - before.Played);
            return Math.Clamp((share - 50) / PossessionPerPoint, -MostForPossession, MostForPossession);
        };
    }

    private static double Round(double value) => Math.Round(value, 2);
}
