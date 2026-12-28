using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// Timelines for matches whose provider only counts shots and corners (the Süper Lig). The scoreboard, which is asked for
/// every few seconds anyway, has these counts: when one goes up between two looks, that is when it happened. Whatever
/// happened while nobody was looking can't be timed and is left out, and so is a count that jumps by several at once,
/// because then the provider has caught up with something earlier. Lost in a restart. Singleton.
/// </summary>
public sealed class ObservedTimelines(TimeProvider timeProvider)
{
    /// <summary>Two looks further apart than this leave a gap.</summary>
    public static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(90);

    /// <summary>More shots and corners than this in one go are the provider catching up.</summary>
    public const int MostAtOnce = 3;

    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(30);

    private readonly ExpiringMap<string, Watched> _watched = new(capacity: 300, timeProvider);

    /// <returns>Null if the match was never looked at while it was in play.</returns>
    public MatchTimeline? Of(string leagueCode, string matchId) =>
        _watched.TryGet(Key(leagueCode, matchId), out var watched) ? watched.Timeline : null;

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
        _watched.Set(key, Next(before, totals, clock, match.Status == MatchStatus.HalfTime, now), KeepFor);
    }

    private static Watched Next(Watched? before, MatchTotals totals, string clock, bool isHalfTime, DateTimeOffset now)
    {
        var known = before?.Timeline ?? new MatchTimeline(TimelineSource.Observed, [], []);
        if (before is not null && now - before.LookedAt <= LongestGap && Continue(known.Actions, before.Totals, totals, clock) is { } actions)
        {
            // The break says 45', which may be earlier than the end of the first half.
            var last = known.Seen[^1];
            var seen = isHalfTime || last.To == clock ? known.Seen : [.. known.Seen.SkipLast(1), last with { To = clock }];
            return new Watched(known with { Actions = actions, Seen = seen }, Highest(before.Totals, totals), now);
        }

        // Nothing has happened yet: then it is known from the start.
        var nothingYet = before is null && totals == MatchTotals.None;
        return new Watched(known with { Seen = [.. known.Seen, new SeenSpan(nothingYet ? "1'" : clock, clock)] }, totals, now);
    }

    /// <returns>The actions with those since the last look; null if it is too much at once to have happened just now.</returns>
    private static IReadOnlyList<MatchAction>? Continue(IReadOnlyList<MatchAction> actions, MatchTotals before, MatchTotals now, string clock)
    {
        if (before == now)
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

    /// <summary>
    /// Now and then an answer is older than the one before it. Going by the highest counts, nothing is counted a second
    /// time when they come back; a shot the provider takes away for good hides the next one instead.
    /// </summary>
    private static MatchTotals Highest(MatchTotals a, MatchTotals b)
    {
        static TeamTotals Of(TeamTotals a, TeamTotals b) =>
            new(Math.Max(a.Shots, b.Shots), Math.Max(a.ShotsOnTarget, b.ShotsOnTarget), Math.Max(a.Corners, b.Corners));

        return new MatchTotals(Of(a.Home, b.Home), Of(a.Away, b.Away));
    }

    private static string? Clock(Match match) => match.Status == MatchStatus.HalfTime
        ? "45'"
        : match.Clock is { Length: > 0 } clock && char.IsAsciiDigit(clock[0]) ? clock : null;

    private static string Key(string leagueCode, string matchId) => $"{leagueCode}/{matchId}";

    private sealed record Watched(MatchTimeline Timeline, MatchTotals Totals, DateTimeOffset LookedAt);
}
