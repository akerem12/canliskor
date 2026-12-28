using CanliSkor.Core.Services;

namespace CanliSkor.Core.Domain;

/// <summary>
/// What a player did in one or more matches of one competition. A number that is null isn't counted there: the Süper Lig
/// has no key passes, interceptions, recoveries and duels. It is never taken for a zero.
/// </summary>
/// <param name="Tackles">Won or not.</param>
/// <param name="GoalsConceded">By the team while the player was on the pitch.</param>
/// <param name="CleanSheets">Matches without conceding.</param>
/// <param name="KeyPasses">Passes that led to a shot.</param>
public sealed record PlayerNumbers(
    int Matches,
    int Starts,
    int Minutes,
    int Goals = 0,
    int Assists = 0,
    int Shots = 0,
    int ShotsOnTarget = 0,
    int Tackles = 0,
    int FoulsCommitted = 0,
    int FoulsSuffered = 0,
    int YellowCards = 0,
    int RedCards = 0,
    int Saves = 0,
    int GoalsConceded = 0,
    int CleanSheets = 0,
    int? Passes = null,
    int? AccuratePasses = null,
    int? KeyPasses = null,
    int? Interceptions = null,
    int? Recoveries = null,
    int? Duels = null,
    int? DuelsWon = null)
{
    /// <summary>Who plays this little may well have no pass or touch, so that nothing says whether they are counted.</summary>
    private const int TooShortToTell = 15;

    public static readonly PlayerNumbers None = new(0, 0, 0);

    /// <summary>
    /// Added up. What isn't counted in one of them isn't known for all of them together either, except for a few minutes'
    /// play, where it is as good as nothing.
    /// </summary>
    public static PlayerNumbers Sum(IReadOnlyCollection<PlayerNumbers> parts)
    {
        int? Known(Func<PlayerNumbers, int?> pick) =>
            parts.Any(part => pick(part) is not null) && parts.All(part => pick(part) is not null || part.Minutes <= TooShortToTell)
                ? parts.Sum(part => pick(part) ?? 0)
                : null;

        return new PlayerNumbers(
            parts.Sum(part => part.Matches),
            parts.Sum(part => part.Starts),
            parts.Sum(part => part.Minutes),
            parts.Sum(part => part.Goals),
            parts.Sum(part => part.Assists),
            parts.Sum(part => part.Shots),
            parts.Sum(part => part.ShotsOnTarget),
            parts.Sum(part => part.Tackles),
            parts.Sum(part => part.FoulsCommitted),
            parts.Sum(part => part.FoulsSuffered),
            parts.Sum(part => part.YellowCards),
            parts.Sum(part => part.RedCards),
            parts.Sum(part => part.Saves),
            parts.Sum(part => part.GoalsConceded),
            parts.Sum(part => part.CleanSheets),
            Known(part => part.Passes),
            Known(part => part.AccuratePasses),
            Known(part => part.KeyPasses),
            Known(part => part.Interceptions),
            Known(part => part.Recoveries),
            Known(part => part.Duels),
            Known(part => part.DuelsWon));
    }
}

/// <summary>A player's season in one competition, and the latest matches of it they played in.</summary>
/// <param name="Season">Nothing but zeros for whoever hasn't played in it this season.</param>
/// <param name="LastTen">Fewer if there haven't been so many, like <paramref name="LastFive"/>.</param>
/// <param name="Matches">The matches of <paramref name="LastTen"/>, newest first.</param>
public sealed record PlayerForm(
    string LeagueCode,
    string PlayerId,
    PlayerNumbers Season,
    PlayerNumbers LastTen,
    PlayerNumbers LastFive,
    IReadOnlyList<PlayedMatch> Matches);

/// <param name="TeamId">Whom the player played for: one of the two.</param>
public sealed record PlayedMatch(Match Match, string TeamId, PlayerNumbers Numbers);

/// <summary>Some leaderboards of a competition that are shown together.</summary>
public sealed record LeaderBoards(string LeagueCode, IReadOnlyList<LeaderBoard> Boards);

/// <param name="MinMinutes">Whoever has played less isn't on it. Null where minutes don't matter.</param>
public sealed record LeaderBoard(BoardKind Kind, IReadOnlyList<BoardEntry> Entries, int? MinMinutes = null);

/// <param name="Value">What the board is ordered by.</param>
/// <param name="Total">On a board per 90 minutes, how many there are in all.</param>
public sealed record BoardEntry(
    string PlayerId,
    string PlayerName,
    Team Team,
    PlayerPosition? Position,
    double Value,
    int? Total = null,
    int? Minutes = null,
    string? PhotoUrl = null);

public enum BoardGroup
{
    /// <summary>Per 90 minutes.</summary>
    Rates,
    Shooting,
    Play,
    Discipline,
}

public enum BoardKind
{
    GoalsPer90,
    AssistsPer90,
    ShotsOnTarget,
    Shots,
    AccuratePasses,
    Saves,
    YellowCards,
    Fouls,
}

/// <summary>How the teams of a table have been doing, at home and away, lately and all season.</summary>
public sealed record LeagueForm(string LeagueCode, IReadOnlyList<LeagueFormGroup> Groups);

/// <param name="Teams">In the order of the official table.</param>
public sealed record LeagueFormGroup(string Name, IReadOnlyList<TeamForm> Teams);

/// <param name="LastTen">The latest matches; fewer if there haven't been so many, like <paramref name="LastFive"/>.</param>
/// <param name="CleanSheets">Matches without conceding.</param>
/// <param name="Scoreless">Matches without scoring.</param>
/// <param name="Last">The latest five results, the newest last.</param>
public sealed record TeamForm(
    Team Team,
    TeamRecord All,
    TeamRecord Home,
    TeamRecord Away,
    TeamRecord LastTen,
    TeamRecord LastFive,
    int CleanSheets,
    int Scoreless,
    IReadOnlyList<MatchResult> Last);
