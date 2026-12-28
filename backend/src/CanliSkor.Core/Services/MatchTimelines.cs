using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// The one timeline of a match that everything is drawn from: the provider's own if it writes one, else what our server
/// saw itself. Either is brought in line with the match's events, which are the first to know of a goal and of one that
/// VAR took back, so a goal is in it once, as a goal, and never as a shot on target or a penalty beside it. Singleton.
/// </summary>
public sealed class MatchTimelines(ObservedTimelines observed)
{
    /// <summary>A count follows the event it belongs to within so many minutes, and is never much ahead of it.</summary>
    private const int LatestAfter = 3;

    private const int EarliestBefore = 1;

    /// <returns>Null if it isn't known when anything happened.</returns>
    public MatchTimeline? Of(MatchDetail detail)
    {
        var match = detail.Match;
        var seen = observed.Of(match.LeagueCode, match.Id);
        if (detail.Timeline is { } written)
        {
            return written with { Actions = WithoutGoalsTakenBack(written.Actions, detail), Possession = seen?.Possession };
        }

        return seen is null ? null : seen with { Actions = WithEvents(seen, detail.Events) };
    }

    /// <summary>More goals written down than the score has: whichever the events don't know was disallowed, or is told twice.</summary>
    private static IReadOnlyList<MatchAction> WithoutGoalsTakenBack(IReadOnlyList<MatchAction> actions, MatchDetail detail)
    {
        if (detail.Match.Score is not { } score)
        {
            return actions;
        }

        var result = actions.ToList();
        foreach (var (side, goals) in new[] { (TeamSide.Home, score.Home), (TeamSide.Away, score.Away) })
        {
            var tooMany = result.Count(action => action.Type == MatchActionType.Goal && action.Side == side) - goals;
            var known = detail.Events.Where(e => e.Side == side && IsOwnShot(e.Type)).Select(e => MatchClock.Parse(e.Clock)).OfType<MatchClock>().ToList();
            for (var i = result.Count - 1; i >= 0 && tooMany > 0; i--)
            {
                if (result[i] is { Type: MatchActionType.Goal } goal && goal.Side == side
                    && MatchClock.Parse(goal.Clock) is { } at && !known.Exists(clock => at.Since(clock) is >= -1 and <= 1))
                {
                    result.RemoveAt(i);
                    tooMany--;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Counts only say "a shot on target". The events say which of them was a goal or a penalty, by whom, and the exact
    /// minute. An event whose count hasn't followed yet stands for itself, if we were looking at that time.
    /// </summary>
    private static IReadOnlyList<MatchAction> WithEvents(MatchTimeline seen, IReadOnlyList<MatchEvent> events)
    {
        var result = seen.Actions.ToList();
        var taken = new HashSet<MatchAction>(ReferenceEqualityComparer.Instance);
        foreach (var told in events.Where(e => IsOwnShot(e.Type) || e.Type == MatchEventType.PenaltyMissed))
        {
            if (MatchClock.Parse(told.Clock) is not { } at || !seen.Seen.Any(span => IsWithin(at, span)))
            {
                continue;
            }

            var isGoal = told.Type != MatchEventType.PenaltyMissed;
            var its = result
                .Select((action, index) => (action, index, after: MatchClock.Parse(action.Clock)?.Since(at)))
                .Where(shot => shot.action.IsShot && shot.action.Side == told.Side && !taken.Contains(shot.action) && shot.after is >= -EarliestBefore and <= LatestAfter)
                // A goal was on target; a penalty that wasn't one may have been either.
                .OrderBy(shot => isGoal && shot.action.Type != MatchActionType.ShotOnTarget)
                .ThenBy(shot => Math.Abs(shot.after!.Value))
                .Select(shot => (int?)shot.index)
                .FirstOrDefault();

            var action = new MatchAction(
                isGoal ? MatchActionType.Goal : its is { } known ? result[known].Type : MatchActionType.OtherShot,
                told.Side,
                told.Clock,
                Player: told.Player,
                PlayerId: told.PlayerId,
                IsPenalty: told.Type is MatchEventType.PenaltyGoal or MatchEventType.PenaltyMissed);
            taken.Add(action);
            if (its is { } index)
            {
                result[index] = action;
            }
            else
            {
                var next = result.FindIndex(other => MatchClock.Parse(other.Clock) > at);
                result.Insert(next < 0 ? result.Count : next, action);
            }
        }

        return result;
    }

    /// <summary>A goal that came from a shot of the team it counts for.</summary>
    private static bool IsOwnShot(MatchEventType type) => type is MatchEventType.Goal or MatchEventType.PenaltyGoal;

    private static bool IsWithin(MatchClock at, SeenSpan span) =>
        // The scoreboard's clock may be a minute behind the event's.
        MatchClock.Parse(span.From) <= at && MatchClock.Parse(span.To) is { } to && (at <= to || at.Since(to) is <= 1);
}
