using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// Pure parsing and assembly of ESPN Core API league leaders (<c>goalsLeaders</c> / <c>assistsLeaders</c>)
/// into <see cref="LeagueLeaders"/>.
/// </summary>
internal static partial class EspnLeadersMapper
{
    internal const int MaxLeadersPerCategory = 15;

    internal sealed record RawLeaderStub(
        string PlayerId,
        string AthleteUrl,
        string? TeamId,
        string? TeamUrl,
        int Appearances,
        int Goals,
        int Assists);

    public static (string LeagueName, string? LeadersUrl) ParseLeagueRoot(JsonElement root, string fallbackLeagueName)
    {
        var name = ReadNonEmptyString(root, "displayName")
            ?? ReadNonEmptyString(root, "name")
            ?? fallbackLeagueName;

        string? leadersUrl = null;
        if (root.TryGetProperty("season", out var season) && season.ValueKind == JsonValueKind.Object)
        {
            if (season.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Object)
            {
                leadersUrl = ReadHttpsRef(type, "leaders");
            }

            leadersUrl ??= ReadHttpsRef(season, "leaders");
        }

        return (name, leadersUrl);
    }

    public static (IReadOnlyList<RawLeaderStub> Scorers, IReadOnlyList<RawLeaderStub> Assisters) ExtractRawLeaders(JsonElement leadersRoot)
    {
        if (!leadersRoot.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Array)
        {
            return ([], []);
        }

        var scorerCategory = FindCategory(categories, "goalsLeaders", "goals");
        var assistCategory = FindCategory(categories, "assistsLeaders", "assists");

        var scorers = scorerCategory is { } sc ? ExtractCategory(sc, isGoals: true) : [];
        var assisters = assistCategory is { } ac ? ExtractCategory(ac, isGoals: false) : [];

        return (scorers, assisters);
    }

    public static (string Name, PlayerPosition? Position)? ParseAthlete(JsonElement root)
    {
        var name = ReadNonEmptyString(root, "displayName") ?? ReadNonEmptyString(root, "fullName");
        if (name is null)
        {
            return null;
        }

        PlayerPosition? position = null;
        if (root.TryGetProperty("position", out var pos) && pos.ValueKind == JsonValueKind.Object)
        {
            position = EspnRosterMapper.MapPosition(ReadNonEmptyString(pos, "abbreviation"));
        }

        return (name, position);
    }

    public static Team? ParseTeam(JsonElement root, string fallbackId)
    {
        var id = ReadNonEmptyString(root, "id") ?? (string.IsNullOrWhiteSpace(fallbackId) ? null : fallbackId);
        var name = ReadNonEmptyString(root, "displayName") ?? ReadNonEmptyString(root, "name");
        if (id is null || name is null)
        {
            return null;
        }

        var shortName = ReadNonEmptyString(root, "shortDisplayName") ?? name;
        string? logoUrl = null;
        if (root.TryGetProperty("logos", out var logos) && logos.ValueKind == JsonValueKind.Array)
        {
            foreach (var logo in logos.EnumerateArray())
            {
                if (logo.ValueKind != JsonValueKind.Object) continue;
                var href = ReadNonEmptyString(logo, "href");
                if (href is null) continue;

                logoUrl ??= href;
                if (logo.TryGetProperty("rel", out var rel) && rel.ValueKind == JsonValueKind.Array)
                {
                    var isDefault = false;
                    foreach (var r in rel.EnumerateArray())
                    {
                        if (r.ValueKind == JsonValueKind.String && string.Equals(r.GetString(), "default", StringComparison.OrdinalIgnoreCase))
                        {
                            isDefault = true;
                            break;
                        }
                    }

                    if (isDefault)
                    {
                        logoUrl = href;
                        break;
                    }
                }
            }
        }

        return new Team(id, name, shortName, logoUrl);
    }

    public static LeagueLeaders BuildLeaders(
        string leagueCode,
        string leagueName,
        IReadOnlyList<RawLeaderStub> rawScorers,
        IReadOnlyList<RawLeaderStub> rawAssisters,
        IReadOnlyDictionary<string, (string Name, PlayerPosition? Position)> athletes,
        IReadOnlyDictionary<string, Team> teams)
    {
        List<LeagueLeader> MapList(IReadOnlyList<RawLeaderStub> stubs)
        {
            var result = new List<LeagueLeader>(stubs.Count);
            foreach (var stub in stubs)
            {
                if (!athletes.TryGetValue(stub.PlayerId, out var athlete)) continue;
                if (stub.TeamId is null || !teams.TryGetValue(stub.TeamId, out var team)) continue;

                result.Add(new LeagueLeader(
                    stub.PlayerId,
                    athlete.Name,
                    team,
                    athlete.Position,
                    stub.Appearances,
                    stub.Goals,
                    stub.Assists));
            }

            return result;
        }

        return new LeagueLeaders(leagueCode, leagueName, MapList(rawScorers), MapList(rawAssisters));
    }

    private static JsonElement? FindCategory(JsonElement categories, string preferred, string fallback)
    {
        JsonElement? fallbackMatch = null;
        foreach (var cat in categories.EnumerateArray())
        {
            if (cat.ValueKind != JsonValueKind.Object) continue;
            var name = ReadNonEmptyString(cat, "name");
            if (string.Equals(name, preferred, StringComparison.Ordinal))
            {
                return cat;
            }

            if (fallbackMatch is null && string.Equals(name, fallback, StringComparison.Ordinal))
            {
                fallbackMatch = cat;
            }
        }

        return fallbackMatch;
    }

    private static List<RawLeaderStub> ExtractCategory(JsonElement category, bool isGoals)
    {
        if (!category.TryGetProperty("leaders", out var leaders) || leaders.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<RawLeaderStub>(MaxLeadersPerCategory);
        foreach (var entry in leaders.EnumerateArray())
        {
            if (result.Count >= MaxLeadersPerCategory) break;
            if (entry.ValueKind != JsonValueKind.Object) continue;

            var athleteUrl = ReadHttpsRef(entry, "athlete");
            var playerId = athleteUrl is not null ? ExtractNumericId(athleteUrl, "/athletes/") : null;
            if (athleteUrl is null || playerId is null) continue;

            var teamUrl = ReadHttpsRef(entry, "team");
            var teamId = teamUrl is not null ? ExtractNumericId(teamUrl, "/teams/") : null;

            var shortDisplay = ReadNonEmptyString(entry, "shortDisplayValue") ?? string.Empty;
            var display = ReadNonEmptyString(entry, "displayValue") ?? string.Empty;

            var primaryValue = entry.TryGetProperty("value", out var valEl) && valEl.ValueKind == JsonValueKind.Number
                ? (int)Math.Round(valEl.GetDouble())
                : 0;

            var matches = ParseInt(ShortMatchesRegex(), shortDisplay)
                ?? ParseInt(LongMatchesRegex(), display)
                ?? 0;
            var goals = ParseInt(ShortGoalsRegex(), shortDisplay)
                ?? ParseInt(LongGoalsRegex(), display)
                ?? (isGoals ? primaryValue : 0);
            var assists = ParseInt(ShortAssistsRegex(), shortDisplay)
                ?? ParseInt(LongAssistsRegex(), display)
                ?? (!isGoals ? primaryValue : 0);

            var primary = isGoals ? goals : assists;
            if (primary <= 0) continue;

            result.Add(new RawLeaderStub(playerId, athleteUrl, teamId, teamUrl, matches, goals, assists));
        }

        return result;
    }

    internal static string? ExtractNumericId(string url, string marker)
    {
        var idx = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        var start = idx + marker.Length;
        var end = start;
        while (end < url.Length && char.IsAsciiDigit(url[end]))
        {
            end++;
        }

        return end > start ? url[start..end] : null;
    }

    private static int? ParseInt(Regex regex, string input)
    {
        if (string.IsNullOrEmpty(input)) return null;
        var match = regex.Match(input);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string? ReadHttpsRef(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var obj) || obj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var href = ReadNonEmptyString(obj, "$ref");
        return href?.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadNonEmptyString(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = el.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    [GeneratedRegex(@"\bM:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ShortMatchesRegex();

    [GeneratedRegex(@"\bG:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ShortGoalsRegex();

    [GeneratedRegex(@"\bA:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ShortAssistsRegex();

    [GeneratedRegex(@"\bMatches:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex LongMatchesRegex();

    [GeneratedRegex(@"\bGoals:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex LongGoalsRegex();

    [GeneratedRegex(@"\bAssists:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex LongAssistsRegex();
}
