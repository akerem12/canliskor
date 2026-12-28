using CanliSkor.Infrastructure.Transfermarkt;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <summary>Whether two names can be the same club or person. On its own that never proves they are.</summary>
internal static class NameWords
{
    /// <summary>What clubs are called besides their name. "Istanbul" too: half a dozen clubs carry it.</summary>
    private static readonly HashSet<string> ClubNoise = new(StringComparer.Ordinal)
    {
        "fc", "fk", "sk", "sfk", "jk", "afc", "as", "bb", "spor", "kulubu", "club", "belediye", "buyuksehir", "istanbul",
    };

    /// <summary>
    /// Whether one team's name is the other's or a shorter form of it: "Rizespor" and "Çaykur Rizespor", but not
    /// "Manchester United" and "Manchester City".
    /// </summary>
    public static bool SameClub(string one, string other)
    {
        var (a, b) = (ClubWords(one), ClubWords(other));
        return a.Length > 0 && b.Length > 0 && (a.All(b.Contains) || b.All(a.Contains));
    }

    /// <summary>
    /// Whether every word of the shorter name is in the longer one, an initial standing for any word that begins with
    /// it: "J. Doe" and "Jane Doe", but not "J. Doe" and "Mary Doe". At least one whole word has to be the same.
    /// </summary>
    public static bool SamePerson(string one, string other)
    {
        var (a, b) = (Words(one), Words(other));
        return string.Concat(a) is { Length: > 1 } joined && joined == string.Concat(b) || Contains(a, b) || Contains(b, a);
    }

    private static bool Contains(string[] longer, string[] shorter)
    {
        var left = longer.ToList();
        var wholeWords = 0;

        // The long words first, so an initial can't take the word another one needs.
        foreach (var word in shorter.OrderByDescending(word => word.Length))
        {
            var at = left.IndexOf(word);
            if (at >= 0)
            {
                wholeWords += word.Length > 1 ? 1 : 0;
            }
            else
            {
                at = left.FindIndex(other => (word.Length == 1 || other.Length == 1) && word[0] == other[0]);
            }

            if (at < 0)
            {
                return false;
            }

            left.RemoveAt(at);
        }

        return wholeWords > 0;
    }

    private static string[] ClubWords(string name)
    {
        // "Konyaspor" and "Konya".
        var words = Words(name).Select(word => word.Length > 6 && word.EndsWith("spor", StringComparison.Ordinal) ? word[..^4] : word).ToArray();
        var telling = words.Where(word => !ClubNoise.Contains(word)).ToArray();
        return telling.Length > 0 ? telling : words;
    }

    /// <summary>Lower case and without accents. The letters replaced here have no accent that could be taken off.</summary>
    private static string[] Words(string name) => TransfermarktMatcher.Normalize(name
            .Replace("ß", "ss", StringComparison.Ordinal)
            .Replace("æ", "ae", StringComparison.OrdinalIgnoreCase)
            .Replace("œ", "oe", StringComparison.OrdinalIgnoreCase)
            .Replace("ł", "l", StringComparison.OrdinalIgnoreCase)
            .Replace("đ", "d", StringComparison.OrdinalIgnoreCase)
            .Replace("'", "", StringComparison.Ordinal)
            .Replace("’", "", StringComparison.Ordinal))
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(word => word == "jr" ? "junior" : word)
        .ToArray();
}
