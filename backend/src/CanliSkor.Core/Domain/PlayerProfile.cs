namespace CanliSkor.Core.Domain;

public enum AbsenceCategory
{
    Injury,
    RedCardSuspension,
    YellowCardSuspension,
    Absence,
}

/// <summary>An injury or absence (red/yellow card suspension, national call-up, etc.) entry for a player.</summary>
public sealed record PlayerInjury(
    string Name,
    string? StartDate,
    string? EndDate,
    string? Duration,
    int? GamesMissed,
    bool IsCurrent,
    bool IsSuspension,
    AbsenceCategory Category = AbsenceCategory.Injury,
    string? Competition = null);

/// <summary>A player's club transfer / loan history entry.</summary>
public sealed record PlayerTransfer(
    string? Season,
    string? Date,
    string? FromClub,
    string? FromClubLogoUrl,
    string? ToClub,
    string? ToClubLogoUrl,
    string? Fee,
    bool IsLoan);

/// <summary>Modest aggregated stats for a player in a previous season.</summary>
public sealed record PlayerSeasonHistory(
    string Season,
    int Appearances,
    int Starts,
    int Goals,
    int Assists,
    int YellowCards,
    int RedCards);

/// <summary>Who a player is, and what they have done this season in each competition.</summary>
/// <param name="Position">Null if the provider doesn't say.</param>
/// <param name="Nationality">Country name, e.g. "Germany". Null if unknown.</param>
/// <param name="FlagUrl">Picture of that country's flag. Null if unknown.</param>
/// <param name="HeightCm">Null if unknown.</param>
/// <param name="Team">The club the player is registered with. Null if unknown.</param>
/// <param name="Competitions">This season's competitions with at least one statistic, the player's main league first.</param>
/// <param name="PhotoUrl">Portrait image URL when enriched.</param>
/// <param name="PreferredFoot">e.g. "right", "left", "both" when enriched.</param>
/// <param name="MarketValue">Formatted market value (e.g. "€65.00M") when enriched.</param>
/// <param name="ContractUntil">ISO date string (e.g. "2029-06-30") when enriched.</param>
/// <param name="Injuries">Recent injuries and absences (newest first) when enriched; null if enrichment wasn't available.</param>
/// <param name="Transfers">Club transfer &amp; loan history (newest first) when enriched.</param>
/// <param name="SeasonHistory">Modest aggregated performance totals from previous seasons (newest first).</param>
public sealed record PlayerProfile(
    string Id,
    string Name,
    string? Jersey,
    PlayerPosition? Position,
    string? Nationality,
    string? FlagUrl,
    int? Age,
    int? HeightCm,
    Team? Team,
    IReadOnlyList<PlayerCompetitionStats> Competitions,
    string? PhotoUrl = null,
    string? PreferredFoot = null,
    string? MarketValue = null,
    string? ContractUntil = null,
    IReadOnlyList<PlayerInjury>? Injuries = null,
    IReadOnlyList<PlayerTransfer>? Transfers = null,
    IReadOnlyList<PlayerSeasonHistory>? SeasonHistory = null);

/// <summary>One player's season in one competition. All counts.</summary>
/// <param name="Name">E.g. "2026-27 Turkish Super Lig".</param>
/// <param name="LeagueCode">The competition's code, e.g. "tur.1". Null if the provider doesn't say.</param>
/// <param name="TeamName">The team played for there: the club, or the national team. Null if unknown.</param>
/// <param name="SubstituteAppearances">Known for the player's main league only; null elsewhere.</param>
/// <param name="CleanSheets">Goalkeepers only, like <paramref name="Saves"/> and <paramref name="GoalsConceded"/>; null for everyone else.</param>
public sealed record PlayerCompetitionStats(
    string Name,
    string? LeagueCode,
    string? TeamName,
    int Starts,
    int? SubstituteAppearances,
    int Goals,
    int Assists,
    int Shots,
    int ShotsOnTarget,
    int YellowCards,
    int RedCards,
    int FoulsCommitted,
    int FoulsSuffered,
    int Offsides,
    int? CleanSheets,
    int? Saves,
    int? GoalsConceded);
