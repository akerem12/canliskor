namespace CanliSkor.Core.Domain;

/// <summary>What a driver or a constructor achieved in all of Formula 1.</summary>
/// <param name="Name">The name the statistics go by; a constructor's covers every engine it raced with.</param>
/// <param name="CountryCode">Two letters, "GB"; null if unknown.</param>
/// <param name="Born">Null for a constructor.</param>
/// <param name="TitleYears">The seasons whose championship was won, oldest first.</param>
/// <param name="Seasons">Newest first.</param>
public sealed record F1Career(
    string Name,
    string? CountryCode,
    DateOnly? Born,
    DateOnly? Died,
    F1CareerTotals Totals,
    IReadOnlyList<int> TitleYears,
    IReadOnlyList<F1CareerSeason> Seasons);

/// <param name="Starts">Races started; a constructor's count once, however many cars it entered.</param>
/// <param name="Podiums">Of a constructor: of all its cars, so there can be two in a race.</param>
/// <param name="BestResult">Null if no race was ever finished.</param>
/// <param name="GrandSlams">Pole, win, fastest lap and every lap led; null for a constructor.</param>
/// <param name="OneTwoFinishes">First and second in the same race; null for a driver.</param>
public sealed record F1CareerTotals(
    int Titles,
    int Starts,
    int Wins,
    int Podiums,
    int Poles,
    int FastestLaps,
    decimal Points,
    int SprintWins,
    int? BestChampionshipPosition,
    int? BestResult,
    int? GrandSlams,
    int? OneTwoFinishes);

/// <param name="Position">In the championship; null without a place in it.</param>
/// <param name="Teams">Whom a driver drove for. Empty for a constructor.</param>
public sealed record F1CareerSeason(
    int Year,
    int? Position,
    bool Champion,
    IReadOnlyList<string> Teams,
    int Starts,
    int Wins,
    int Podiums,
    int Poles,
    int FastestLaps,
    decimal Points);

/// <param name="Url">The picture itself, small enough for a page.</param>
/// <param name="DarkUrl">The one for a dark page, if that is another.</param>
/// <param name="PageUrl">Names its author and licence, and must be linked wherever the picture is shown large; null if there is no such page.</param>
public sealed record F1Image(string Url, string? DarkUrl = null, string? PageUrl = null);

/// <param name="Career">Null if the statistics don't know the driver (who never started a race) or couldn't be loaded.</param>
/// <param name="CareerMissing">True if the statistics couldn't be loaded.</param>
/// <param name="Pictures">Best first; the first that can be loaded is the one to show.</param>
public sealed record F1DriverProfile(F1Driver Driver, F1Career? Career, bool CareerMissing, IReadOnlyList<F1Image> Pictures);

/// <inheritdoc cref="F1DriverProfile"/>
public sealed record F1ConstructorProfile(F1Constructor Constructor, F1Career? Career, bool CareerMissing, IReadOnlyList<F1Image> Pictures);
