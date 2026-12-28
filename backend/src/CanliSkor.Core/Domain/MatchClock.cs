using System.Globalization;
using System.Text.RegularExpressions;

namespace CanliSkor.Core.Domain;

/// <summary>A match minute as it is written, taken apart: "45'+2'" is minute 45 with 2 added. They compare in match order.</summary>
public readonly partial record struct MatchClock(int Minute, int Added) : IComparable<MatchClock>
{
    /// <summary>The two halves and those of extra time.</summary>
    public static readonly IReadOnlyList<MatchHalf> Halves = [new(0, 45), new(45, 45), new(90, 15), new(105, 15)];

    /// <summary>Which of <see cref="Halves"/>. The last minute of each belongs to it with and without added time.</summary>
    public int Half => Minute switch
    {
        <= 45 => 0,
        <= 90 => 1,
        <= 105 => 2,
        _ => 3,
    };

    /// <summary>Minutes since the half began.</summary>
    public int Into => Minute - Halves[Half].After + Added;

    /// <returns>Null for anything that isn't a match minute.</returns>
    public static MatchClock? Parse(string? clock) =>
        clock is not null && Pattern().Match(clock) is { Success: true } found
            ? new MatchClock(Number(found.Groups[1]), found.Groups[2].Success ? Number(found.Groups[2]) : 0)
            : null;

    /// <returns>How many minutes were played from the earlier to this one, negative if it is the later. Null if they are of different halves.</returns>
    public int? Since(MatchClock earlier) => Half == earlier.Half ? Into - earlier.Into : null;

    public int CompareTo(MatchClock other) => (Minute, Added).CompareTo((other.Minute, other.Added));

    public static bool operator <(MatchClock a, MatchClock b) => a.CompareTo(b) < 0;

    public static bool operator >(MatchClock a, MatchClock b) => a.CompareTo(b) > 0;

    public static bool operator <=(MatchClock a, MatchClock b) => a.CompareTo(b) <= 0;

    public static bool operator >=(MatchClock a, MatchClock b) => a.CompareTo(b) >= 0;

    private static int Number(Group digits) => int.Parse(digits.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(\d{1,3})'?(?:\s*\+\s*(\d{1,2}))?")]
    private static partial Regex Pattern();
}

/// <param name="After">The last minute before it.</param>
/// <param name="Regular">Its minutes without added time.</param>
public sealed record MatchHalf(int After, int Regular)
{
    /// <param name="into">1 for its first minute.</param>
    public MatchClock At(int into) => into <= Regular ? new MatchClock(After + into, 0) : new MatchClock(After + Regular, into - Regular);
}
