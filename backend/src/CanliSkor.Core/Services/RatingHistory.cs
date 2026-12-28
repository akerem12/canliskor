using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>How a player's rating moved during a match, short enough to go along with every live update.</summary>
public static class RatingHistory
{
    /// <summary>Two points are at least so many minutes apart, the last one excepted.</summary>
    public const int MinutesBetween = 3;

    /// <returns>
    /// The history with this value at its end. The same value again adds nothing; a new one takes the place of the
    /// last point as long as that is too close to the one before it, or belongs to the same minute (a correction).
    /// </returns>
    public static IReadOnlyList<RatingPoint> Add(IReadOnlyList<RatingPoint> history, int minute, decimal value)
    {
        if (history.Count == 0)
        {
            return [new RatingPoint(minute, value)];
        }

        var last = history[^1];
        if (last.Value == value)
        {
            return history;
        }

        if (minute <= last.Minute)
        {
            return [.. history.SkipLast(1), last with { Value = value }];
        }

        var isTooClose = history.Count > 1 && last.Minute - history[^2].Minute < MinutesBetween;
        return [.. isTooClose ? history.SkipLast(1) : history, new RatingPoint(minute, value)];
    }
}
