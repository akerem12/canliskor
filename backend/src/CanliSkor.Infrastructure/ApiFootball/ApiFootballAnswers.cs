using System.Globalization;
using System.Text.Json;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <param name="Status">Their short code, e.g. "1H" or "HT".</param>
internal sealed record ApiFixture(int Id, int LeagueId, int Season, DateTimeOffset KickoffUtc, string? Status, ApiTeam Home, ApiTeam Away);

internal sealed record ApiTeam(int Id, string Name);

internal sealed record ApiTeamPlayers(int TeamId, IReadOnlyList<ApiPlayer> Players);

/// <param name="Name">Often with the first name cut short, e.g. "J. Doe".</param>
/// <param name="Rating">Null without a usable one: whoever hasn't played has "0" or nothing.</param>
/// <param name="Minutes">Null for whoever hasn't played.</param>
/// <param name="Stats">Only the detailed (nullable) numbers are filled in. Goals, shots and cards we have from elsewhere, and sooner.</param>
internal sealed record ApiPlayer(int Id, string Name, int? Number, decimal? Rating, PlayerMatchStats Stats, int? Minutes = null);

/// <summary>Today's requests, as the API counts them.</summary>
internal sealed record ApiCount(int Used, int Limit);

/// <summary>What an answer with status 200 complains about, the gravest last.</summary>
internal enum ApiComplaint
{
    None,

    /// <summary>Something about this one request.</summary>
    Request,

    /// <summary>Too many requests this minute.</summary>
    TooFast,

    /// <summary>Today's requests are used up.</summary>
    DayUsedUp,

    /// <summary>The key, the account or the plan isn't good for this.</summary>
    Refused,
}

/// <summary>
/// Reads the API's answers. Numbers come as numbers or as text, and anything may be missing or null, so every field
/// is read on its own: one odd player mustn't cost the ratings of the other thirty.
/// </summary>
internal static class ApiFootballAnswers
{
    /// <summary>Errors come with status 200, as an object named after what is wrong; an empty list means there is none.</summary>
    public static ApiComplaint Complaint(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return ApiComplaint.Request;
        }

        if (!root.TryGetProperty("errors", out var errors))
        {
            return ApiComplaint.None;
        }

        return errors.ValueKind switch
        {
            JsonValueKind.Null => ApiComplaint.None,
            JsonValueKind.Array when errors.GetArrayLength() == 0 => ApiComplaint.None,
            JsonValueKind.Object => errors.EnumerateObject().Select(error => error.Name switch
            {
                "token" or "access" or "plan" => ApiComplaint.Refused,
                "requests" => ApiComplaint.DayUsedUp,
                "rateLimit" => ApiComplaint.TooFast,
                _ => ApiComplaint.Request,
            }).DefaultIfEmpty(ApiComplaint.None).Max(),
            _ => ApiComplaint.Request,
        };
    }

    /// <summary>Only the numbers. The same answer holds the account's name and mail address, which nobody here needs.</summary>
    public static ApiCount? Count(JsonElement root) =>
        Get(Get(root, "response"), "requests") is { } requests
        && Whole(requests, "current") is { } used and >= 0
        && Whole(requests, "limit_day") is { } limit and > 0
            ? new ApiCount(used, limit)
            : null;

    /// <summary>Without those that lack something to tell them by.</summary>
    public static IReadOnlyList<ApiFixture>? Fixtures(JsonElement root) => List(root, "response", item =>
        Get(item, "fixture") is { } fixture
        && Get(item, "league") is { } league
        && Get(item, "teams") is { } teams
        && Whole(fixture, "id") is { } id
        && Whole(league, "id") is { } leagueId
        && Whole(league, "season") is { } season
        && DateTimeOffset.TryParse(Text(fixture, "date"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var kickoff)
        && Team(Get(teams, "home")) is { } home
        && Team(Get(teams, "away")) is { } away
            ? new ApiFixture(id, leagueId, season, kickoff.ToUniversalTime(), Text(Get(fixture, "status"), "short"), home, away)
            : null);

    public static IReadOnlyList<ApiTeamPlayers>? Players(JsonElement root)
    {
        // In some matches the API leaves out a count where it has a zero in others, for all players alike. So a count that
        // anybody in the match has is a zero for whoever played and is without it; one that nobody has wasn't taken.
        var taken = (List(root, "response", item => List(item, "players", CountsIn)) ?? []).SelectMany(players => players).SelectMany(counts => counts).ToHashSet();

        return List(root, "response", item =>
            Whole(Get(item, "team"), "id") is { } teamId && List(item, "players", player => Player(player, taken)) is { } players
                ? new ApiTeamPlayers(teamId, players)
                : null);
    }

    private static ApiPlayer? Player(JsonElement item, HashSet<(string Group, string Name)> taken)
    {
        var player = Get(item, "player");
        if (Whole(player, "id") is not { } id || Text(player, "name") is not { Length: > 0 } name)
        {
            return null;
        }

        var statistics = StatisticsOf(item);
        var games = Get(statistics, "games");
        var rating = Number(games, "rating");
        int? minutes = Whole(games, "minutes") is > 0 and var played ? played : null;
        return new ApiPlayer(
            id, name, Whole(games, "number"), rating is > 0 and <= 10 ? rating : null, Stats(statistics, minutes is null ? [] : taken), minutes);
    }

    private static readonly (string Group, string Name)[] Counts =
    [
        ("passes", "key"), ("tackles", "total"), ("tackles", "interceptions"), ("tackles", "blocks"),
        ("duels", "total"), ("duels", "won"), ("dribbles", "attempts"), ("dribbles", "success"),
    ];

    private static List<(string Group, string Name)> CountsIn(JsonElement player) =>
        [.. Counts.Where(count => Whole(Get(StatisticsOf(player), count.Group), count.Name) is not null)];

    private static JsonElement? StatisticsOf(JsonElement player) =>
        player.TryGetProperty("statistics", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0 ? list[0] : null;

    /// <summary>What isn't given stays null, unless it was counted for others in this match.</summary>
    private static PlayerMatchStats Stats(JsonElement? statistics, HashSet<(string Group, string Name)> taken)
    {
        int? Count(string group, string name) => (Whole(Get(statistics, group), name) ?? (taken.Contains((group, name)) ? 0 : null)) is { } count and >= 0 ? count : null;
        static int? PartOf(int? part, int? total) => part <= total ? part : null;

        var passes = Count("passes", "total");
        var duels = Count("duels", "total");
        var duelsWon = PartOf(Count("duels", "won"), duels);
        var dribbles = Count("dribbles", "attempts");
        return new PlayerMatchStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
        {
            TotalPasses = passes,
            // Called accuracy, but it is a count.
            AccuratePasses = PartOf(Count("passes", "accuracy"), passes),
            KeyPasses = Count("passes", "key"),
            TotalTackles = Count("tackles", "total"),
            Interceptions = Count("tackles", "interceptions"),
            BlockedShots = Count("tackles", "blocks"),
            DuelsWon = duelsWon,
            DuelsLost = duels - duelsWon,
            TotalDribbles = dribbles,
            SuccessfulDribbles = PartOf(Count("dribbles", "success"), dribbles),
            PenaltiesMissed = Count("penalty", "missed"),
            PenaltiesSaved = Count("penalty", "saved"),
            PenaltiesConceded = Count("penalty", "commited"),
        };
    }

    private static ApiTeam? Team(JsonElement? team) =>
        Whole(team, "id") is { } id && Text(team, "name") is { Length: > 0 } name ? new ApiTeam(id, name) : null;

    private static List<T>? List<T>(JsonElement parent, string name, Func<JsonElement, T?> read)
        where T : class =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(read).OfType<T>().ToList()
            : null;

    /// <summary>An object inside another; null if there is none.</summary>
    private static JsonElement? Get(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } from && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static string? Text(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } from && from.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    private static decimal? Number(JsonElement? parent, string name) =>
        decimal.TryParse(Text(parent, name), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    private static int? Whole(JsonElement? parent, string name) =>
        int.TryParse(Text(parent, name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
}
