namespace CanliSkor.Core.Services;

/// <param name="Total">How many goals, say, in all.</param>
public sealed record RateCandidate(string PlayerId, int Total);

public sealed record RateLeader(string PlayerId, int Total, int Minutes, double Per90);

/// <summary>
/// Who has most per 90 minutes. The source only orders players by how many they have in all, and each player's minutes
/// cost a request. So they are gone through from the top until nobody further down can get among the best any more: with
/// the least minutes allowed, their total isn't enough. What comes out is right, not just the best of those looked at.
/// </summary>
public static class RateLeaders
{
    /// <summary>Five whole matches. In less a single goal makes too much of a difference.</summary>
    public const int EnoughMinutes = 450;

    /// <summary>So many are looked up at a time.</summary>
    public const int Step = 10;

    /// <summary>A third of the season so far, and never less than <see cref="EnoughMinutes"/>.</summary>
    /// <param name="mostMatches">Of any player.</param>
    public static int MinMinutes(int mostMatches) => Math.Max(EnoughMinutes, 30 * mostMatches);

    public static double Per90(int total, int minutes) => total * 90.0 / minutes;

    /// <param name="candidates">In order of their totals, the most first.</param>
    /// <param name="isEverybody">Nobody else has any at all; otherwise somebody left out may have as many as the last one here.</param>
    /// <param name="minutesOf">Minutes by player id. Somebody missing has none.</param>
    public static async Task<IReadOnlyList<RateLeader>> FindAsync(
        IReadOnlyList<RateCandidate> candidates,
        bool isEverybody,
        int minMinutes,
        int count,
        Func<IReadOnlyList<string>, Task<IReadOnlyDictionary<string, int>>> minutesOf)
    {
        var found = new List<RateLeader>();
        for (var done = 0; ;)
        {
            var most = done < candidates.Count ? candidates[done].Total : isEverybody || candidates.Count == 0 ? 0 : candidates[^1].Total;
            var bound = Per90(most, minMinutes);
            var certain = found
                .Where(leader => leader.Per90 > bound)
                .OrderByDescending(leader => leader.Per90).ThenByDescending(leader => leader.Total).ThenBy(leader => leader.PlayerId, StringComparer.Ordinal)
                .Take(count)
                .ToList();
            if (certain.Count == count || done >= candidates.Count)
            {
                return certain;
            }

            var next = candidates.Skip(done).Take(Step).ToList();
            var minutes = await minutesOf([.. next.Select(candidate => candidate.PlayerId)]);
            found.AddRange(next
                .Select(candidate => (candidate, Minutes: minutes.GetValueOrDefault(candidate.PlayerId)))
                .Where(entry => entry.Minutes >= minMinutes)
                .Select(entry => new RateLeader(entry.candidate.PlayerId, entry.candidate.Total, entry.Minutes, Per90(entry.candidate.Total, entry.Minutes))));
            done += next.Count;
        }
    }
}
