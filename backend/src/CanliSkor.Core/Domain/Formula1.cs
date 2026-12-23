namespace CanliSkor.Core.Domain;

/// <param name="Name">E.g. "Australian Grand Prix".</param>
/// <param name="Date">The day of the race; all that is known of races before 2005.</param>
/// <param name="StartUtc">Null if only the day is known.</param>
/// <param name="Sessions">Practice, qualifying and sprint, in the order they are held. Empty if the source has none (before 2006).</param>
public sealed record F1Race(
    int Season,
    int Round,
    string Name,
    string Circuit,
    string? Locality,
    string? Country,
    DateOnly Date,
    DateTimeOffset? StartUtc,
    IReadOnlyList<F1Session> Sessions)
{
    /// <summary>A race may take three hours at most, stoppages included.</summary>
    public static readonly TimeSpan LongestRace = TimeSpan.FromHours(3);

    public F1Session? Sprint => Sessions.FirstOrDefault(s => s.Type == F1SessionType.Sprint);

    /// <summary>By the clock alone: the source has no live data. Without a start time the race takes the whole day.</summary>
    public F1RaceStatus StatusAt(DateTimeOffset now)
    {
        var start = StartUtc ?? StartOf(Date);
        var end = StartUtc is null ? start.AddDays(1) : start + LongestRace;
        return now < start ? F1RaceStatus.Upcoming : now < end ? F1RaceStatus.InProgress : F1RaceStatus.Finished;
    }

    internal static DateTimeOffset StartOf(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

public enum F1RaceStatus
{
    Upcoming,
    InProgress,
    Finished,
}

/// <param name="StartUtc">Null if only the day is known.</param>
public sealed record F1Session(F1SessionType Type, DateOnly Date, DateTimeOffset? StartUtc)
{
    public bool HasStartedAt(DateTimeOffset now) => now >= (StartUtc ?? F1Race.StartOf(Date));
}

public enum F1SessionType
{
    Practice1,
    Practice2,
    Practice3,
    SprintQualifying,
    Sprint,
    Qualifying,
}

/// <param name="Code">E.g. "VER"; null for drivers of the past.</param>
/// <param name="Article">The title of the driver's article in the English Wikipedia; null if there is none.</param>
public sealed record F1Driver(string Id, string GivenName, string FamilyName, string? Code, DateOnly? Born = null, string? Article = null);

/// <param name="Article">The title of its article in the English Wikipedia; null if there is none.</param>
public sealed record F1Constructor(string Id, string Name, string? Article = null);

/// <summary>One line of a race's or a sprint's result.</summary>
/// <param name="Position">The place in the list. Drivers who didn't finish have one too; see <paramref name="Outcome"/>.</param>
/// <param name="Points">Not always whole: half points for a shortened race, shares of a fastest lap in the 1950s.</param>
/// <param name="Time">The winner's race time ("1:23:06.801") or the gap to it ("+2.974"); null for lapped and retired drivers.</param>
/// <param name="LapsBehind">Laps down on the winner; null if unknown.</param>
/// <param name="Reason">Why a driver stopped, in the source's words ("Engine"); null if it says nothing beyond the outcome.</param>
/// <param name="FastestLap">True for the driver with the race's fastest lap.</param>
public sealed record F1Result(
    int Position,
    F1Outcome Outcome,
    F1Driver Driver,
    F1Constructor? Constructor,
    string? Number,
    int? Grid,
    int? Laps,
    int? LapsBehind,
    decimal Points,
    string? Time,
    string? Reason,
    bool FastestLap);

public enum F1Outcome
{
    Classified,
    Retired,
    Disqualified,
    Excluded,
    Withdrawn,
    DidNotQualify,
    DidNotStart,
}

/// <summary>Who won a round. Three races of the 1950s have two winners, who shared a car.</summary>
public sealed record F1Winner(int Round, F1Driver Driver, F1Constructor? Constructor);

/// <param name="Rank">Null for a driver without a place in the championship.</param>
/// <param name="Constructors">Every team driven for that season.</param>
public sealed record F1DriverStanding(int? Rank, F1Driver Driver, IReadOnlyList<F1Constructor> Constructors, decimal Points, int Wins);

/// <param name="Rank">Null for a team without a place in the championship.</param>
public sealed record F1ConstructorStanding(int? Rank, F1Constructor Constructor, decimal Points, int Wins);

/// <summary>Data as visitors get it.</summary>
/// <param name="Outdated">True if it should have been renewed but the source couldn't be reached: the last known data.</param>
public sealed record F1Data<T>(T Value, DateTimeOffset FetchedAtUtc, bool Outdated)
    where T : class;

/// <param name="Winners">Empty before the race, and while the result isn't known.</param>
public sealed record F1CalendarEntry(F1Race Race, F1RaceStatus Status, IReadOnlyList<F1Winner> Winners);

/// <param name="Results">Empty before the race, and while the result isn't known.</param>
public sealed record F1RaceResult(F1Race Race, F1RaceStatus Status, IReadOnlyList<F1Result> Results);
