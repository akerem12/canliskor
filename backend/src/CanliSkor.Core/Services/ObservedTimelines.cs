using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// Timelines for matches whose provider only counts shots and corners (the Süper Lig). The scoreboard, which is asked for
/// every few seconds anyway, has these counts: when one goes up between two looks, that is when it happened. Whatever
/// happened while nobody was looking can't be timed and is left out, and so is a count that jumps by several at once,
/// because then the provider has caught up with something earlier. A count that goes down and stays down was a mistake,
/// or a goal VAR took back: then the last such action goes too. Lost in a restart. Singleton.
/// </summary>
public sealed class ObservedTimelines(TimeProvider timeProvider)
{
    /// <summary>Two looks further apart than this leave a gap.</summary>
    public static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(90);

    /// <summary>More shots and corners than this in one go are the provider catching up.</summary>
    public const int MostAtOnce = 3;

    /// <summary>Now and then an answer is older than the one before it. A count that has been lower for so long isn't one of those.</summary>
    public static readonly TimeSpan CorrectedAfter = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Until a match's first count, zeros may mean that nothing has happened or that nobody counts, which many leagues'
    /// scoreboards don't tell apart. A count that only begins after this minute says nothing about the time before: with
    /// some 35 shots and corners a match, a real quarter of an hour without any is rarer than one in two hundred.
    /// </summary>
    public const int FirstCountUntil = 15;

    /// <summary>So that last week's match still has its chart, unless the server was started anew since.</summary>
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(10);

    private readonly ExpiringMap<string, Watched> _watched = new(capacity: 300, timeProvider);

    /// <returns>Null if the match was never looked at while it was in play, and as long as nothing but zeros came.</returns>
    public MatchTimeline? Of(string leagueCode, string matchId) =>
        _watched.TryGet(Key(leagueCode, matchId), out var watched) && watched.IsCounted ? watched.Timeline : null;

    /// <param name="match">As it is on the scoreboard now. Those not in play, or without counts, tell nothing.</param>
    public void Look(Match match)
    {
        if (!match.Status.IsInPlay() || match.Totals is not { } totals || Clock(match) is not { } clock)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        var key = Key(match.LeagueCode, match.Id);
        _watched.TryGet(key, out var before);
        var isCounted = before is { IsCounted: true } || !SameCounts(totals, MatchTotals.None) || totals.HomePossession is not null;
        if (isCounted && before is { IsCounted: false } && MatchClock.Parse(clock) is not { Minute: <= FirstCountUntil })
        {
            before = null;
        }

        var next = Next(before, totals, clock, match.Status == MatchStatus.HalfTime, now) with { IsCounted = isCounted };
        if (totals.HomePossession is { } home && match.Status == MatchStatus.Live)
        {
            next = next with { Timeline = next.Timeline with { Possession = With(next.Timeline.Possession ?? [], new PossessionPoint(clock, home)) } };
        }

        _watched.Set(key, next, KeepFor);
    }

    private static Watched Next(Watched? before, MatchTotals totals, string clock, bool isHalfTime, DateTimeOffset now)
    {
        var known = before?.Timeline ?? new MatchTimeline(TimelineSource.Observed, [], []);
        if (before is not null && now - before.LookedAt <= LongestGap && Continue(known.Actions, before.Totals, totals, clock) is { } actions)
        {
            // The break says 45', which may be earlier than the end of the first half.
            var last = known.Seen[^1];
            var seen = isHalfTime || last.To == clock ? known.Seen : [.. known.Seen.SkipLast(1), last with { To = clock }];
            var highest = Highest(before.Totals, totals);
            DateTimeOffset? lowerSince = SameCounts(highest, totals) ? null : before.LowerSince ?? now;
            if (lowerSince is { } since && now - since >= CorrectedAfter)
            {
                return new Watched(known with { Actions = TakeBack(actions, highest, totals), Seen = seen }, totals, now, null);
            }

            return new Watched(known with { Actions = actions, Seen = seen }, highest, now, lowerSince);
        }

        // Nothing has happened yet: then it is known from the start.
        var nothingYet = before is null && SameCounts(totals, MatchTotals.None);
        return new Watched(known with { Seen = [.. known.Seen, new SeenSpan(nothingYet ? "1'" : clock, clock)] }, totals, now, null);
    }

    /// <returns>The actions with those since the last look; null if it is too much at once to have happened just now.</returns>
    private static IReadOnlyList<MatchAction>? Continue(IReadOnlyList<MatchAction> actions, MatchTotals before, MatchTotals now, string clock)
    {
        if (SameCounts(before, now))
        {
            return actions;
        }

        var result = actions.ToList();
        foreach (var (side, earlier, later) in new[] { (TeamSide.Home, before.Home, now.Home), (TeamSide.Away, before.Away, now.Away) })
        {
            var shots = Math.Max(0, later.Shots - earlier.Shots);
            var onTarget = Math.Max(0, later.ShotsOnTarget - earlier.ShotsOnTarget);
            var corners = Math.Max(0, later.Corners - earlier.Corners);

            for (var i = 0; i < shots; i++)
            {
                result.Add(new MatchAction(i < onTarget ? MatchActionType.ShotOnTarget : MatchActionType.OtherShot, side, clock));
            }

            // Counted as a shot at the look before, as one on target only now.
            if (onTarget > shots && result.FindLastIndex(a => a.Side == side && a.IsShot) is >= 0 and var last)
            {
                result[last] = result[last] with { Type = MatchActionType.ShotOnTarget };
            }

            result.AddRange(Enumerable.Repeat(new MatchAction(MatchActionType.Corner, side, clock), corners));
        }

        return result.Count - actions.Count > MostAtOnce ? null : result;
    }

    /// <summary>The latest ones go, as many as the counts went down by. What was counted before the first look isn't among them.</summary>
    private static List<MatchAction> TakeBack(IReadOnlyList<MatchAction> actions, MatchTotals before, MatchTotals now)
    {
        var result = actions.ToList();
        void Remove(TeamSide side, MatchActionType type, int count)
        {
            for (; count > 0 && result.FindLastIndex(a => a.Side == side && a.Type == type) is >= 0 and var last; count--)
            {
                result.RemoveAt(last);
            }
        }

        foreach (var (side, earlier, later) in new[] { (TeamSide.Home, before.Home, now.Home), (TeamSide.Away, before.Away, now.Away) })
        {
            var shots = Math.Max(0, earlier.Shots - later.Shots);
            var onTarget = Math.Max(0, earlier.ShotsOnTarget - later.ShotsOnTarget);
            Remove(side, MatchActionType.ShotOnTarget, Math.Min(shots, onTarget));
            Remove(side, MatchActionType.OtherShot, shots - onTarget);
            Remove(side, MatchActionType.Corner, earlier.Corners - later.Corners);

            // Still a shot, but not on target after all.
            for (var i = onTarget - shots; i > 0 && result.FindLastIndex(a => a.Side == side && a.Type == MatchActionType.ShotOnTarget) is >= 0 and var last; i--)
            {
                result[last] = result[last] with { Type = MatchActionType.OtherShot };
            }
        }

        return result;
    }

    /// <summary>Going by the highest counts, nothing is counted a second time when an older answer comes in between.</summary>
    private static MatchTotals Highest(MatchTotals a, MatchTotals b)
    {
        static TeamTotals Of(TeamTotals a, TeamTotals b) =>
            new(Math.Max(a.Shots, b.Shots), Math.Max(a.ShotsOnTarget, b.ShotsOnTarget), Math.Max(a.Corners, b.Corners));

        return new MatchTotals(Of(a.Home, b.Home), Of(a.Away, b.Away));
    }

    private static bool SameCounts(MatchTotals a, MatchTotals b) => a.Home == b.Home && a.Away == b.Away;

    /// <summary>The latest of each minute.</summary>
    private static IReadOnlyList<PossessionPoint> With(IReadOnlyList<PossessionPoint> points, PossessionPoint point) =>
        points.Count > 0 && points[^1] == point ? points
        : [.. points.Count > 0 && points[^1].Clock == point.Clock ? points.SkipLast(1) : points, point];

    private static string? Clock(Match match) => match.Status == MatchStatus.HalfTime
        ? "45'"
        : match.Clock is { Length: > 0 } clock && char.IsAsciiDigit(clock[0]) ? clock : null;

    private static string Key(string leagueCode, string matchId) => $"{leagueCode}/{matchId}";

    /// <param name="Totals">The highest counts so far, corrections aside.</param>
    /// <param name="LowerSince">Since when the counts have been below that.</param>
    /// <param name="IsCounted">Whether anything but zeros has ever come.</param>
    private sealed record Watched(MatchTimeline Timeline, MatchTotals Totals, DateTimeOffset LookedAt, DateTimeOffset? LowerSince, bool IsCounted = false);
}
