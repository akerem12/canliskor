using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// Pure translation of ESPN's Core API to <see cref="PlayerNumbers"/>. The statistics of a season and of a single match
/// have the same shape, and the matches add up to the season.
/// </summary>
internal static partial class EspnPlayerNumbersMapper
{
    /// <returns>Null if the player wasn't on the pitch, or the answer has no statistics.</returns>
    public static PlayerNumbers? MapNumbers(JsonElement root)
    {
        var stats = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var stat in Items(Property(Property(root, "splits"), "categories")).SelectMany(category => Items(Property(category, "stats"))))
        {
            if (Text(stat, "name") is { } name && Property(stat, "value") is { ValueKind: JsonValueKind.Number } value)
            {
                stats[name] = value.GetDouble();
            }
        }

        int Count(string name) => (int)Math.Round(stats.GetValueOrDefault(name));
        int? CountIf(bool isCounted, string name) => isCounted && stats.ContainsKey(name) ? Count(name) : null;

        if (Count("appearances") <= 0)
        {
            return null;
        }

        // ESPN writes a zero for what it doesn't count. Every pass is a touch: fewer touches than passes, and they were
        // only counted for a part of the matches, and with them everything else that needs a close look.
        var hasPasses = Count("totalPasses") > 0;
        var isClose = Count("touches") > 0 && Count("touches") >= Count("totalPasses");
        return new PlayerNumbers(
            Count("appearances"),
            Count("starts"),
            Count("minutes"),
            Count("totalGoals"),
            Count("goalAssists"),
            Count("totalShots"),
            Count("shotsOnTarget"),
            Count("totalTackles"),
            Count("foulsCommitted"),
            Count("foulsSuffered"),
            Count("yellowCards"),
            Count("redCards"),
            Count("saves"),
            Count("goalsConceded"),
            Count("cleanSheet"),
            CountIf(hasPasses, "totalPasses"),
            CountIf(hasPasses, "accuratePasses"),
            CountIf(isClose, "shotAssists"),
            CountIf(isClose, "interceptions"),
            CountIf(isClose, "recoveries"),
            CountIf(isClose, "duels"),
            CountIf(isClose, "duelsWon"));
    }

    /// <summary>
    /// Where the numbers of a player's latest season in a competition are: one address for each club and stage. What ESPN
    /// calls the total is that of the latest club alone, and a season has an entry for each club and stage.
    /// </summary>
    /// <returns>Null if there is no season.</returns>
    public static (int Year, IReadOnlyList<string> Parts)? LatestSeason(JsonElement log, string leagueCode)
    {
        var parts = new List<(int Year, string Url)>();
        foreach (var entry in Items(Property(log, "entries")))
        {
            var season = SeasonOf().Match(Reference(entry, "season") ?? "");
            if (!season.Success || season.Groups["league"].Value != leagueCode)
            {
                continue;
            }

            var year = int.Parse(season.Groups["year"].Value, CultureInfo.InvariantCulture);
            parts.AddRange(Items(Property(entry, "statistics"))
                .Where(statistics => Text(statistics, "type") == "team")
                // The address given is that of the "home" part, though its numbers are the whole ones. The other says so.
                .Select(statistics => Reference(statistics, "statistics"))
                .OfType<string>()
                .Select(url => (year, HomePart().Replace(url, "/statistics/0"))));
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var latest = parts.Max(part => part.Year);
        return (latest, [.. parts.Where(part => part.Year == latest).Select(part => part.Url).Distinct(StringComparer.Ordinal)]);
    }

    /// <returns>The matches of the page the player took part in, and how many pages there are.</returns>
    public static (IReadOnlyList<(string MatchId, string TeamId)> Played, int Pages) MapEventLog(JsonElement root)
    {
        var events = Property(root, "events");
        var played = Items(Property(events, "items"))
            .Where(item => Property(item, "played") is { ValueKind: JsonValueKind.True })
            .Select(item => (MatchId: Reference(item, "event") is { } url ? EspnLeadersMapper.ExtractNumericId(url, "/events/") : null, TeamId: Text(item, "teamId")))
            .Where(item => item is { MatchId: not null, TeamId: not null })
            .Select(item => (item.MatchId!, item.TeamId!))
            .ToList();
        return (played, Property(events, "pageCount") is { ValueKind: JsonValueKind.Number } pages ? pages.GetInt32() : 1);
    }

    /// <summary>One of the league's leaderboards, in order.</summary>
    /// <param name="Matches">Only told where goals or assists are counted.</param>
    /// <param name="StatisticsUrl">Where the player's whole numbers are.</param>
    public sealed record Leader(string PlayerId, string TeamId, string AthleteUrl, int Value, int Matches, string? StatisticsUrl);

    public static IReadOnlyList<Leader> MapCategory(JsonElement root, string name) =>
        Items(Property(root, "categories")).FirstOrDefault(category => Text(category, "name") == name) is { ValueKind: JsonValueKind.Object } found
            ? Items(Property(found, "leaders")).Select(MapLeader).OfType<Leader>().ToList()
            : [];

    private static Leader? MapLeader(JsonElement entry)
    {
        var athlete = Reference(entry, "athlete");
        var team = Reference(entry, "team");
        var playerId = athlete is null ? null : EspnLeadersMapper.ExtractNumericId(athlete, "/athletes/");
        var teamId = team is null ? null : EspnLeadersMapper.ExtractNumericId(team, "/teams/");
        if (playerId is null || teamId is null || Property(entry, "value") is not { ValueKind: JsonValueKind.Number } value || value.GetDouble() < 1)
        {
            return null;
        }

        var matches = MatchesIn().Match(Text(entry, "displayValue") ?? "");
        return new Leader(
            playerId, teamId, athlete!, (int)Math.Round(value.GetDouble()),
            matches.Success ? int.Parse(matches.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            Reference(entry, "statistics"));
    }

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static IEnumerable<JsonElement> Items(JsonElement array) => array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];

    private static string? Text(JsonElement parent, string name) =>
        Property(parent, name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;

    private static string? Reference(JsonElement parent, string name) => EspnRef.Follow(Text(Property(parent, name), "$ref"));

    [GeneratedRegex(@"/leagues/(?<league>[a-z0-9._-]+)/seasons/(?<year>\d{4})(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex SeasonOf();

    [GeneratedRegex(@"/statistics/1(?=\?|$)", RegexOptions.CultureInvariant)]
    private static partial Regex HomePart();

    [GeneratedRegex(@"\bMatches:\s*(\d{1,3})\b", RegexOptions.CultureInvariant)]
    private static partial Regex MatchesIn();
}
