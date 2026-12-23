using CanliSkor.Core.Domain;
using CanliSkor.Core.Time;

namespace CanliSkor.Api.Contracts;

// Every answer says when its data was fetched, and whether it is outdated: the last known data, served because the
// source couldn't be reached.

/// <param name="Seasons">Years, newest first.</param>
public sealed record F1SeasonsResponse(IReadOnlyList<int> Seasons, DateTimeOffset LastUpdatedUtc, bool Outdated);

/// <param name="Races">In order; none if the season's calendar isn't out.</param>
public sealed record F1CalendarResponse(int Season, IReadOnlyList<F1RaceResponse> Races, DateTimeOffset LastUpdatedUtc, bool Outdated);

/// <param name="Date">The day of the race, always known.</param>
/// <param name="Start">In Istanbul time, like every kickoff; null for races before 2005.</param>
/// <param name="Winners">Usually one; two when they shared a car (1950s). Empty until the result is known.</param>
public sealed record F1RaceResponse(
    int Round,
    string RaceName,
    string Circuit,
    string? Locality,
    string? Country,
    DateOnly Date,
    DateTimeOffset? Start,
    F1RaceStatus Status,
    IReadOnlyList<F1SessionResponse> Sessions,
    IReadOnlyList<F1WinnerResponse> Winners);

public sealed record F1SessionResponse(F1SessionType Type, DateOnly Date, DateTimeOffset? Start);

public sealed record F1WinnerResponse(F1DriverResponse Driver, string? Team);

public sealed record F1DriverResponse(string Id, string GivenName, string FamilyName, string? Abbreviation);

/// <param name="Results">Empty until the result is known.</param>
public sealed record F1RaceResultResponse(
    int Season, F1RaceResponse Race, IReadOnlyList<F1ResultResponse> Results, DateTimeOffset LastUpdatedUtc, bool Outdated);

/// <param name="Time">The winner's race time, or the gap to it; null for lapped and retired drivers.</param>
/// <param name="Reason">Why a driver stopped, in the source's words; null if unknown.</param>
public sealed record F1ResultResponse(
    int Position,
    F1Outcome Outcome,
    F1DriverResponse Driver,
    string? Team,
    string? Number,
    int? Grid,
    int? Laps,
    int? LapsBehind,
    decimal Points,
    string? Time,
    string? Reason,
    bool FastestLap);

public sealed record F1DriverStandingsResponse(
    int Season, IReadOnlyList<F1DriverStandingResponse> Rows, DateTimeOffset LastUpdatedUtc, bool Outdated);

/// <param name="Position">Null for a driver without a place in the championship.</param>
public sealed record F1DriverStandingResponse(int? Position, F1DriverResponse Driver, IReadOnlyList<string> Teams, decimal Points, int Wins);

public sealed record F1ConstructorStandingsResponse(
    int Season, IReadOnlyList<F1ConstructorStandingResponse> Rows, DateTimeOffset LastUpdatedUtc, bool Outdated);

/// <param name="Position">Null for a team without a place in the championship.</param>
public sealed record F1ConstructorStandingResponse(int? Position, string Id, string Team, decimal Points, int Wins);

/// <param name="Pictures">By driver or constructor id, best first: the first that can be loaded is the one to show. Those without a picture are left out.</param>
public sealed record F1PicturesResponse(IReadOnlyDictionary<string, IReadOnlyList<F1Image>> Pictures, DateTimeOffset LastUpdatedUtc, bool Outdated);

/// <param name="Born">Null if unknown.</param>
/// <param name="CountryCode">Two letters, "GB"; null if unknown.</param>
/// <param name="Career">Null if there are no statistics: see <paramref name="CareerMissing"/>.</param>
/// <param name="CareerMissing">True if the statistics couldn't be loaded; false if the driver never entered a race.</param>
public sealed record F1DriverProfileResponse(
    F1DriverResponse Driver,
    DateOnly? Born,
    DateOnly? Died,
    string? CountryCode,
    IReadOnlyList<F1Image> Pictures,
    F1CareerResponse? Career,
    bool CareerMissing,
    DateTimeOffset LastUpdatedUtc,
    bool Outdated);

/// <inheritdoc cref="F1DriverProfileResponse"/>
public sealed record F1ConstructorProfileResponse(
    string Id,
    string Team,
    string? CountryCode,
    IReadOnlyList<F1Image> Pictures,
    F1CareerResponse? Career,
    bool CareerMissing,
    DateTimeOffset LastUpdatedUtc,
    bool Outdated);

public sealed record F1CareerResponse(F1CareerTotals Totals, IReadOnlyList<int> TitleYears, IReadOnlyList<F1CareerSeason> Seasons);

public static class Formula1ResponseMapping
{
    public static F1PicturesResponse ToResponse(this F1Data<IReadOnlyDictionary<string, IReadOnlyList<F1Image>>> data) =>
        new(data.Value, data.FetchedAtUtc, data.Outdated);

    public static F1DriverProfileResponse ToResponse(this F1Data<F1DriverProfile> data)
    {
        var (driver, career, missing, pictures) = data.Value;
        return new F1DriverProfileResponse(
            driver.ToResponse(), driver.Born ?? career?.Born, career?.Died, career?.CountryCode, pictures, career?.ToResponse(), missing, data.FetchedAtUtc, data.Outdated);
    }

    public static F1ConstructorProfileResponse ToResponse(this F1Data<F1ConstructorProfile> data)
    {
        var (constructor, career, missing, pictures) = data.Value;
        return new F1ConstructorProfileResponse(
            constructor.Id, career?.Name ?? constructor.Name, career?.CountryCode, pictures, career?.ToResponse(), missing, data.FetchedAtUtc, data.Outdated);
    }

    private static F1CareerResponse ToResponse(this F1Career career) => new(career.Totals, career.TitleYears, career.Seasons);

    public static F1SeasonsResponse ToResponse(this F1Data<IReadOnlyList<int>> data) => new(data.Value, data.FetchedAtUtc, data.Outdated);

    public static F1CalendarResponse ToResponse(this F1Data<IReadOnlyList<F1CalendarEntry>> data, int season) =>
        new(season, [.. data.Value.Select(e => e.Race.ToResponse(e.Status, e.Winners))], data.FetchedAtUtc, data.Outdated);

    public static F1RaceResultResponse ToResponse(this F1Data<F1RaceResult> data) => new(
        data.Value.Race.Season,
        data.Value.Race.ToResponse(data.Value.Status, []),
        [.. data.Value.Results.Select(r => new F1ResultResponse(
            r.Position, r.Outcome, r.Driver.ToResponse(), r.Constructor?.Name, r.Number, r.Grid, r.Laps, r.LapsBehind, r.Points, r.Time, r.Reason, r.FastestLap))],
        data.FetchedAtUtc,
        data.Outdated);

    public static F1DriverStandingsResponse ToResponse(this F1Data<IReadOnlyList<F1DriverStanding>> data, int season) => new(
        season,
        [.. data.Value.Select(r => new F1DriverStandingResponse(r.Rank, r.Driver.ToResponse(), [.. r.Constructors.Select(c => c.Name)], r.Points, r.Wins))],
        data.FetchedAtUtc,
        data.Outdated);

    public static F1ConstructorStandingsResponse ToResponse(this F1Data<IReadOnlyList<F1ConstructorStanding>> data, int season) => new(
        season,
        [.. data.Value.Select(r => new F1ConstructorStandingResponse(r.Rank, r.Constructor.Id, r.Constructor.Name, r.Points, r.Wins))],
        data.FetchedAtUtc,
        data.Outdated);

    private static F1RaceResponse ToResponse(this F1Race race, F1RaceStatus status, IReadOnlyList<F1Winner> winners) => new(
        race.Round,
        race.Name,
        race.Circuit,
        race.Locality,
        race.Country,
        race.Date,
        Istanbul(race.StartUtc),
        status,
        [.. race.Sessions.Select(s => new F1SessionResponse(s.Type, s.Date, Istanbul(s.StartUtc)))],
        [.. winners.Select(w => new F1WinnerResponse(w.Driver.ToResponse(), w.Constructor?.Name))]);

    private static F1DriverResponse ToResponse(this F1Driver driver) => new(driver.Id, driver.GivenName, driver.FamilyName, driver.Code);

    private static DateTimeOffset? Istanbul(DateTimeOffset? utc) => utc is { } value ? IstanbulTime.ToIstanbul(value) : null;
}
