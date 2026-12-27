namespace CanliSkor.Core.Domain;

/// <summary>A league table. Cup-style competitions have several groups; a competition without a table has none.</summary>
public sealed record LeagueStandings(string LeagueCode, string LeagueName, IReadOnlyList<StandingsGroup> Groups);

/// <param name="Name">E.g. "Group A1". For a plain league, the season's name.</param>
/// <param name="Rows">In table order.</param>
public sealed record StandingsGroup(string Name, IReadOnlyList<StandingsRow> Rows);

/// <param name="Note">What the position means, e.g. "Champions League" or "Relegation". Null for most rows.</param>
/// <param name="NoteColor">Colour the provider marks that zone with, "#rrggbb". Null if none.</param>
public sealed record StandingsRow(
    int Rank,
    Team Team,
    int Played,
    int Wins,
    int Draws,
    int Losses,
    int GoalsFor,
    int GoalsAgainst,
    int GoalDifference,
    int Points,
    string? Note,
    string? NoteColor);

/// <summary>The club's current head coach / manager, enriched from Transfermarkt when available.</summary>
public sealed record CoachInfo(string Name, int? Age, string? PhotoUrl, string? Since, string? License);

/// <summary>One team: who they are, how they have been doing and what comes next, across every competition they play in.</summary>
/// <param name="LeagueCode">The competition the team was looked up in.</param>
/// <param name="StandingSummary">E.g. "3rd in Turkish Super Lig" (the team's main league). Null if it has no table.</param>
/// <param name="Stadium">Where the team plays its home matches. Null if unknown, and for national teams.</param>
/// <param name="RecentMatches">This season's played matches in all competitions, newest first.</param>
/// <param name="UpcomingMatches">Every scheduled match in all competitions, soonest first.</param>
/// <param name="Competitions">The competitions those matches belong to, with their names; not all of them are followed.</param>
/// <param name="Coach">Current head coach when enriched.</param>
/// <param name="MarketValue">Formatted squad market value (e.g. "€381.50M") when enriched.</param>
public sealed record TeamProfile(
    string LeagueCode,
    Team Team,
    bool IsNationalTeam,
    string? StandingSummary,
    string? Stadium,
    string? StadiumCity,
    IReadOnlyList<Match> RecentMatches,
    IReadOnlyList<Match> UpcomingMatches,
    IReadOnlyList<League> Competitions,
    CoachInfo? Coach = null,
    string? MarketValue = null);

/// <summary>What another source adds to a team's page.</summary>
public sealed record TeamExtras(CoachInfo? Coach, string? MarketValue);

/// <summary>A competition's matches around now: the ones this month and next, in kickoff order.</summary>
public sealed record LeagueFixtures(string LeagueCode, string LeagueName, IReadOnlyList<Match> Matches);

/// <summary>Every team that takes part in a competition this season.</summary>
public sealed record LeagueTeams(string LeagueCode, IReadOnlyList<Team> Teams);

/// <summary>Top scorers and top assisters in a competition for the current season.</summary>
public sealed record LeagueLeaders(
    string LeagueCode,
    string LeagueName,
    IReadOnlyList<LeagueLeader> Scorers,
    IReadOnlyList<LeagueLeader> Assisters);

/// <summary>One player on a competition's scoring or assist leaderboard.</summary>
public sealed record LeagueLeader(
    string PlayerId,
    string PlayerName,
    Team Team,
    PlayerPosition? Position,
    int Appearances,
    int Goals,
    int Assists,
    string? PhotoUrl = null);

/// <summary>Something loaded from the provider plus when we fetched it.</summary>
public sealed record Timestamped<T>(T Value, DateTimeOffset FetchedAtUtc)
    where T : class;
