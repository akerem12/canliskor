using System.Globalization;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Jolpica;

/// <summary>Jolpica's JSON to our models. An entry without what identifies it (a round, a driver) is left out.</summary>
internal static class JolpicaMapper
{
    public static IReadOnlyList<int> Seasons(JolpicaData data) =>
        [.. (data.SeasonTable?.Seasons ?? []).Select(s => Int(s.Season)).OfType<int>()];

    public static IReadOnlyList<F1Race> Races(JolpicaData data) =>
        [.. (data.RaceTable?.Races ?? []).Select(Race).OfType<F1Race>().OrderBy(r => r.Round)];

    public static IReadOnlyList<F1Winner> Winners(JolpicaData data) =>
        [.. from race in data.RaceTable?.Races ?? []
            let round = Int(race.Round)
            where round is not null
            from result in race.Results ?? []
            let driver = Driver(result.Driver)
            where driver is not null
            select new F1Winner(round.Value, driver, Constructor(result.Constructor))];

    public static IReadOnlyList<F1Result> Results(JolpicaData data) =>
        Results(data.RaceTable?.Races?.SelectMany(r => r.Results ?? r.SprintResults ?? []) ?? []);

    public static IReadOnlyList<F1DriverStanding> DriverStandings(JolpicaData data) =>
        [.. from row in (data.StandingsTable?.StandingsLists ?? []).SelectMany(l => l.DriverStandings ?? [])
            let driver = Driver(row.Driver)
            where driver is not null
            select new F1DriverStanding(
                Int(row.Position), driver, [.. (row.Constructors ?? []).Select(Constructor).OfType<F1Constructor>()], Decimal(row.Points), Int(row.Wins) ?? 0)];

    public static IReadOnlyList<F1ConstructorStanding> ConstructorStandings(JolpicaData data) =>
        [.. from row in (data.StandingsTable?.StandingsLists ?? []).SelectMany(l => l.ConstructorStandings ?? [])
            let constructor = Constructor(row.Constructor)
            where constructor is not null
            select new F1ConstructorStanding(Int(row.Position), constructor, Decimal(row.Points), Int(row.Wins) ?? 0)];

    public static IReadOnlyList<F1Driver> Drivers(JolpicaData data) => [.. (data.DriverTable?.Drivers ?? []).Select(Driver).OfType<F1Driver>()];

    public static IReadOnlyList<F1Constructor> Constructors(JolpicaData data) =>
        [.. (data.ConstructorTable?.Constructors ?? []).Select(Constructor).OfType<F1Constructor>()];

    private static F1Race? Race(JolpicaRace race)
    {
        if (Int(race.Season) is not { } season || Int(race.Round) is not { } round || race.RaceName is not { } name || Date(race.Date) is not { } date)
        {
            return null;
        }

        var sessions = new[]
        {
            Session(F1SessionType.Practice1, race.FirstPractice),
            Session(F1SessionType.Practice2, race.SecondPractice),
            Session(F1SessionType.Practice3, race.ThirdPractice),
            // The sprint's qualifying was called "shootout" in 2023.
            Session(F1SessionType.SprintQualifying, race.SprintQualifying ?? race.SprintShootout),
            Session(F1SessionType.Sprint, race.Sprint),
            Session(F1SessionType.Qualifying, race.Qualifying),
        };

        return new F1Race(
            season,
            round,
            name,
            race.Circuit?.CircuitName ?? name,
            race.Circuit?.Location?.Locality,
            race.Circuit?.Location?.Country,
            date,
            Start(date, race.Time),
            [.. sessions.OfType<F1Session>().OrderBy(s => s.StartUtc ?? new DateTimeOffset(s.Date, TimeOnly.MinValue, TimeSpan.Zero))]);
    }

    private static F1Session? Session(F1SessionType type, JolpicaSession? session) =>
        Date(session?.Date) is { } date ? new F1Session(type, date, Start(date, session?.Time)) : null;

    private static List<F1Result> Results(IEnumerable<JolpicaResult> rows)
    {
        var results = rows
            .Where(r => Int(r.Position) is not null)
            .OrderBy(r => Int(r.Position))
            .ToList();
        var winnersLaps = results.Count > 0 ? Int(results[0].Laps) : null;

        return
        [
            .. from row in results
               let driver = Driver(row.Driver)
               where driver is not null
               let outcome = Outcome(row)
               let laps = Int(row.Laps)
               select new F1Result(
                   Int(row.Position)!.Value,
                   outcome,
                   driver,
                   Constructor(row.Constructor),
                   row.Number,
                   Int(row.Grid),
                   laps,
                   winnersLaps - laps is >= 0 and var behind ? behind : null,
                   Decimal(row.Points),
                   row.Time?.Time,
                   Reason(row.Status),
                   row.FastestLap?.Rank == "1"),
        ];
    }

    private static F1Outcome Outcome(JolpicaResult row) => row.PositionText switch
    {
        "D" => F1Outcome.Disqualified,
        "E" => F1Outcome.Excluded,
        "F" => F1Outcome.DidNotQualify,
        "W" => IsDidNotStart(row.Status) ? F1Outcome.DidNotStart : F1Outcome.Withdrawn,
        var text when Int(text) is null => IsDidNotStart(row.Status) ? F1Outcome.DidNotStart : F1Outcome.Retired,
        _ => F1Outcome.Classified,
    };

    private static bool IsDidNotStart(string? status) => string.Equals(status, "Did not start", StringComparison.OrdinalIgnoreCase);

    /// <summary>Only what the outcome and the laps don't already say: "Engine", but not "Finished" or "+2 Laps".</summary>
    private static string? Reason(string? status) =>
        string.IsNullOrWhiteSpace(status) || status.StartsWith('+')
        || status.ToLowerInvariant() is "finished" or "lapped" or "retired" or "disqualified" or "excluded" or "withdrew" or "withdrawn"
            or "did not start" or "did not qualify" or "not classified"
            ? null
            : status;

    private static F1Driver? Driver(JolpicaDriver? driver) =>
        driver is { DriverId: { } id, FamilyName: { } familyName }
            ? new F1Driver(id, driver.GivenName ?? "", familyName, driver.Code, Date(driver.DateOfBirth), Article(driver.Url))
            : null;

    private static F1Constructor? Constructor(JolpicaConstructor? constructor) =>
        constructor is { ConstructorId: { } id, Name: { } name } ? new F1Constructor(id, name, Article(constructor.Url)) : null;

    /// <summary>"http://en.wikipedia.org/wiki/Kimi_R%C3%A4ikk%C3%B6nen" to "Kimi Räikkönen". A link into an article is about something else.</summary>
    private static string? Article(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var link)
        && link is { Host: "en.wikipedia.org", Fragment: "" }
        && link.AbsolutePath.StartsWith("/wiki/", StringComparison.Ordinal)
            ? Uri.UnescapeDataString(link.AbsolutePath["/wiki/".Length..]).Replace('_', ' ')
            : null;

    private static int? Int(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static decimal Decimal(string? text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <param name="time">E.g. "04:00:00Z".</param>
    private static DateTimeOffset? Start(DateOnly date, string? time) =>
        time is not null
        && DateTimeOffset.TryParse(
            $"{date:yyyy-MM-dd}T{time}", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start)
            ? start
            : null;
}
