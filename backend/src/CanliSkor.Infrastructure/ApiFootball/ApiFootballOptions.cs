using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <summary>
/// Player ratings from API-Football. Only with a key, and never while developing, where one lying about in the environment
/// would cost the site its requests. The provider gives access to its data but no licence to publish it, so whether the
/// site is given a key is up to whoever runs it.
/// </summary>
public sealed class ApiFootballOptions
{
    public const string SectionName = "ApiFootball";

    /// <summary>The key is a setting by itself, not part of the section, so it can't end up in appsettings.json by habit.</summary>
    public const string KeySettingName = "API_FOOTBALL_KEY";

    /// <summary>Not a setting: the key goes to this address and to no other.</summary>
    internal const string Host = "v3.football.api-sports.io";

    /// <summary>Our league codes and theirs. Both numbers were seen in answers of the API itself.</summary>
    internal static readonly IReadOnlyDictionary<string, int> LeagueIds = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["tur.1"] = 203,
        ["eng.1"] = 39,
    };

    public bool Enabled { get; set; }

    /// <summary>Whose matches are rated, the most important first.</summary>
    [MinLength(1)]
    public IReadOnlyList<string> Leagues { get; set; } = [];

    /// <summary>
    /// How often a match in play is asked about, if the day's requests allow it. At five minutes a match takes about 23
    /// of the free plan's 100 requests.
    /// </summary>
    [Range(typeof(TimeSpan), "00:01:00", "00:30:00")]
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>So many of a day's requests are never used: a count that is a little off mustn't lead over the limit.</summary>
    [Range(0, 1000)]
    public int KeepUnused { get; set; } = 20;

    /// <summary>
    /// Null if there is no key or it can't be one. Anything but letters and digits is refused here, because the
    /// complaint about an impossible header would repeat its value.
    /// </summary>
    internal static string? KeyFrom(IConfiguration configuration)
    {
        var key = configuration[KeySettingName]?.Trim();
        return key is { Length: >= 16 and <= 128 } && key.All(char.IsAsciiLetterOrDigit) ? key : null;
    }
}
