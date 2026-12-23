namespace CanliSkor.Infrastructure.F1Db;

// The columns of F1DB's tables the app uses.

internal sealed record F1DbCountry(string Id, string? Alpha2Code);

internal sealed record F1DbDriver(
    string Id,
    string Name,
    string? FirstName,
    string? LastName,
    DateOnly? DateOfBirth,
    DateOnly? DateOfDeath,
    string? NationalityCountryId,
    int? BestChampionshipPosition,
    int? BestRaceResult,
    int TotalChampionshipWins,
    int TotalRaceStarts,
    int TotalRaceWins,
    int TotalPodiums,
    decimal TotalPoints,
    int TotalPolePositions,
    int TotalFastestLaps,
    int TotalSprintRaceWins,
    int TotalGrandSlams);

internal sealed record F1DbConstructor(
    string Id,
    string Name,
    string? CountryId,
    int? BestChampionshipPosition,
    int? BestRaceResult,
    int TotalChampionshipWins,
    int TotalRaceStarts,
    int TotalRaceWins,
    int Total1And2Finishes,
    int TotalPodiums,
    decimal TotalPoints,
    int TotalPolePositions,
    int TotalFastestLaps,
    int TotalSprintRaceWins);

/// <summary>A driver's or a constructor's season, whichever id is given.</summary>
internal sealed record F1DbSeason(
    int Year,
    string? DriverId,
    string? ConstructorId,
    int? PositionNumber,
    int TotalRaceStarts,
    int TotalRaceWins,
    int TotalPodiums,
    decimal TotalPoints,
    int TotalPolePositions,
    int TotalFastestLaps);

/// <param name="ChampionshipWon">Only once it is decided; leading it isn't enough.</param>
internal sealed record F1DbStanding(int Year, string? DriverId, string? ConstructorId, bool ChampionshipWon);

internal sealed record F1DbEntry(int Year, string DriverId, string ConstructorId, bool TestDriver);
