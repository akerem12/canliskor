using System.Text.Json.Serialization;

namespace CanliSkor.Infrastructure.Jolpica;

// The parts of Jolpica's (formerly Ergast's) JSON the app uses. Every number arrives as text.

internal sealed record JolpicaResponse([property: JsonPropertyName("MRData")] JolpicaData? Data);

internal sealed record JolpicaData(
    string? Total,
    JolpicaSeasonTable? SeasonTable,
    JolpicaRaceTable? RaceTable,
    JolpicaStandingsTable? StandingsTable,
    JolpicaDriverTable? DriverTable,
    JolpicaConstructorTable? ConstructorTable);

internal sealed record JolpicaDriverTable(IReadOnlyList<JolpicaDriver>? Drivers);

internal sealed record JolpicaConstructorTable(IReadOnlyList<JolpicaConstructor>? Constructors);

internal sealed record JolpicaSeasonTable(IReadOnlyList<JolpicaSeason>? Seasons);

internal sealed record JolpicaSeason(string? Season);

internal sealed record JolpicaRaceTable(IReadOnlyList<JolpicaRace>? Races);

internal sealed record JolpicaRace(
    string? Season,
    string? Round,
    string? RaceName,
    JolpicaCircuit? Circuit,
    string? Date,
    string? Time,
    JolpicaSession? FirstPractice,
    JolpicaSession? SecondPractice,
    JolpicaSession? ThirdPractice,
    JolpicaSession? Qualifying,
    JolpicaSession? Sprint,
    JolpicaSession? SprintShootout,
    JolpicaSession? SprintQualifying,
    IReadOnlyList<JolpicaResult>? Results,
    IReadOnlyList<JolpicaResult>? SprintResults);

internal sealed record JolpicaCircuit(string? CircuitName, JolpicaLocation? Location);

internal sealed record JolpicaLocation(string? Locality, string? Country);

internal sealed record JolpicaSession(string? Date, string? Time);

internal sealed record JolpicaResult(
    string? Number,
    string? Position,
    string? PositionText,
    string? Points,
    JolpicaDriver? Driver,
    JolpicaConstructor? Constructor,
    string? Grid,
    string? Laps,
    string? Status,
    JolpicaTime? Time,
    JolpicaFastestLap? FastestLap);

internal sealed record JolpicaTime(string? Time);

internal sealed record JolpicaFastestLap(string? Rank);

internal sealed record JolpicaDriver(string? DriverId, string? Code, string? GivenName, string? FamilyName, string? DateOfBirth, string? Url);

internal sealed record JolpicaConstructor(string? ConstructorId, string? Name, string? Url);

internal sealed record JolpicaStandingsTable(IReadOnlyList<JolpicaStandingsList>? StandingsLists);

internal sealed record JolpicaStandingsList(
    IReadOnlyList<JolpicaDriverStanding>? DriverStandings,
    IReadOnlyList<JolpicaConstructorStanding>? ConstructorStandings);

internal sealed record JolpicaDriverStanding(
    string? Position, string? Points, string? Wins, JolpicaDriver? Driver, IReadOnlyList<JolpicaConstructor>? Constructors);

internal sealed record JolpicaConstructorStanding(string? Position, string? Points, string? Wins, JolpicaConstructor? Constructor);
