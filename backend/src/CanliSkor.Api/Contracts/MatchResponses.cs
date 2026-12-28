using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;

namespace CanliSkor.Api.Contracts;

// Public API shape. Kept separate from domain models so the domain can evolve
// without silently breaking clients (and vice versa).

/// <param name="Leagues">Leagues without matches on the day are left out.</param>
/// <param name="Completeness">
/// "Loading": the server has just started and some leagues are still on their way (<see cref="Hubs.ILiveScoresClient.MatchListChanged"/>
/// says when they are there). "Partial": some leagues couldn't be loaded. Otherwise "Complete".
/// </param>
/// <param name="MissingLeagues">The codes of the leagues nothing is known about; empty when complete.</param>
/// <param name="Version">Another one whenever anything of this answer is different. Also its ETag.</param>
public sealed record MatchDayResponse(
    DateOnly Date,
    IReadOnlyList<LeagueMatchesResponse> Leagues,
    DayCompleteness Completeness,
    IReadOnlyList<string> MissingLeagues,
    string Version);

public sealed record LeagueMatchesResponse(
    string Code,
    string Name,
    DateTimeOffset LastUpdatedUtc,
    IReadOnlyList<MatchResponse> Matches);

/// <param name="Venue">The stadium, or null if unknown.</param>
/// <param name="Kickoff">Kickoff in Istanbul time, e.g. "2026-10-09T20:00:00+03:00" — an exact instant, ready to display.</param>
/// <param name="Odds">Null if no odds are posted for the match.</param>
/// <param name="IsTimeSet">False while <paramref name="Kickoff"/> is only a placeholder, weeks ahead: its hour means nothing then.</param>
public sealed record MatchResponse(
    string Id,
    string LeagueCode,
    DateTimeOffset Kickoff,
    MatchStatus Status,
    string? Clock,
    TeamResponse HomeTeam,
    TeamResponse AwayTeam,
    ScoreResponse? Score,
    string? Venue,
    OddsResponse? Odds,
    bool IsTimeSet = true);

/// <summary>Decimal 1X2 odds, e.g. 1.22 / 6.00 / 10.50.</summary>
/// <param name="Favorite">"Home" or "Away": the team the market favours; null if both are priced the same.</param>
/// <param name="Provider">The bookmaker, or null if unknown.</param>
public sealed record OddsResponse(decimal Home, decimal Draw, decimal Away, TeamSide? Favorite, string? Provider);

public sealed record TeamResponse(string Id, string Name, string ShortName, string? LogoUrl);

public sealed record ScoreResponse(int Home, int Away);

/// <param name="Stats">Empty before kickoff.</param>
/// <param name="Lineups">Null until both line-ups are announced.</param>
/// <param name="Info">Stadium, referee and crowd; null if none of it is known.</param>
/// <param name="PreviousMeetings">The two teams' latest finished matches against each other (five at most), newest first.</param>
/// <param name="LastUpdatedUtc">When the detail was fetched from the data source.</param>
/// <param name="Ratings">Null if there are none for the match, and always while player ratings are switched off.</param>
/// <param name="NoRatings">
/// Why nobody has a rating: "TooEarly", "Loading" (ask again in a moment) or "NoStatistics". Null if somebody has one, before
/// kickoff, and while player ratings are switched off.
/// </param>
/// <param name="Momentum">Who was on top, minute by minute. Null before kickoff and if the source doesn't tell when anything happened.</param>
public sealed record MatchDetailResponse(
    MatchResponse Match,
    IReadOnlyList<MatchEventResponse> Events,
    IReadOnlyList<MatchStatResponse> Stats,
    MatchLineupsResponse? Lineups,
    MatchInfoResponse? Info,
    IReadOnlyList<PreviousMeetingResponse> PreviousMeetings,
    DateTimeOffset LastUpdatedUtc,
    MatchRatingsResponse? Ratings = null,
    MomentumResponse? Momentum = null,
    NoRatingsReason? NoRatings = null);

/// <param name="Version">Of our own reckoning, which may change.</param>
/// <param name="Source">As for <see cref="MatchAnalysisResponse"/>.</param>
/// <param name="Halves">Those begun: two, or four with extra time.</param>
/// <param name="Actions">What went into it, in match order.</param>
/// <param name="HasPossession">Whether the ball counts too.</param>
public sealed record MomentumResponse(
    string Version,
    TimelineSource Source,
    IReadOnlyList<MomentumHalfResponse> Halves,
    IReadOnlyList<MomentumActionResponse> Actions,
    bool HasPossession);

/// <param name="After">The last minute before it: 0, 45, 90 or 105.</param>
/// <param name="Regular">Its minutes without added time.</param>
/// <param name="Home">One value for each minute so far, added time included; null where nobody was looking.</param>
public sealed record MomentumHalfResponse(int After, int Regular, IReadOnlyList<double?> Home, IReadOnlyList<double?> Away);

public sealed record MomentumActionResponse(MatchActionType Type, TeamSide Side, string Clock, string? Player, bool IsPenalty);

/// <summary>The players' ratings in one match, all by the same source.</summary>
/// <param name="Source">"ApiFootball", or "CanliSkor" for our own.</param>
/// <param name="Version">Of our own rating, which is experimental; null for somebody else's.</param>
/// <param name="UpdatedUtc">When we got them, or worked them out.</param>
/// <param name="IsFinal">False as long as they may still change: during the match and for a while after it.</param>
/// <param name="BestPlayerId">Man of the match; null until it is over, and if too few players are rated to tell.</param>
/// <param name="Players">By player id. Whoever didn't play, or can't be told for certain, is missing.</param>
public sealed record MatchRatingsResponse(
    RatingSource Source,
    string? Version,
    DateTimeOffset UpdatedUtc,
    bool IsFinal,
    string? BestPlayerId,
    IReadOnlyDictionary<string, PlayerRatingResponse> Players);

/// <param name="Value">1 to 10, or null if too little is known about the player.</param>
/// <param name="History">
/// Pairs of match minute and rating, oldest first, the present one last: [[12, 6.7], [31, 7.2]]. In pairs because it goes
/// along with every live update, for thirty players. Empty if it isn't known.
/// </param>
/// <param name="Parts">What our own rating is made of; without a rating, what the player's goals and cards would count. Null for somebody else's.</param>
public sealed record PlayerRatingResponse(decimal? Value, IReadOnlyList<IReadOnlyList<decimal>> History, IReadOnlyList<RatingPartResponse>? Parts);

/// <param name="Value">What it adds to the rating (from 6), or takes from it.</param>
public sealed record RatingPartResponse(RatingPartKind Kind, decimal Value);

/// <summary>Each part is null when unknown.</summary>
public sealed record MatchInfoResponse(string? Venue, string? City, string? Country, string? Referee, int? Attendance);

/// <param name="Kickoff">In Istanbul time, like every kickoff.</param>
/// <param name="Competition">E.g. "2025-26 English Premier League"; null if unknown.</param>
public sealed record PreviousMeetingResponse(
    string Id,
    DateTimeOffset Kickoff,
    string? Competition,
    TeamResponse HomeTeam,
    TeamResponse AwayTeam,
    ScoreResponse Score);

/// <param name="Side">"Home" or "Away": the team the event counts for (an own goal counts for the team that benefits).</param>
/// <param name="Player">Scorer, booked player, or the player coming on.</param>
/// <param name="RelatedPlayer">Assist provider, or the player going off.</param>
/// <param name="PlayerId">Id for the player's profile, or null if unknown; likewise <paramref name="RelatedPlayerId"/>.</param>
public sealed record MatchEventResponse(
    MatchEventType Type,
    string Clock,
    TeamSide Side,
    string? Player,
    string? RelatedPlayer,
    string? PlayerId,
    string? RelatedPlayerId);

public sealed record MatchStatResponse(MatchStatType Type, double Home, double Away);

public sealed record MatchLineupsResponse(TeamLineupResponse Home, TeamLineupResponse Away);

/// <summary>Possible line-ups before the real ones are announced: each team as it started its last match.</summary>
/// <param name="Home">Null if nothing is known for the team, and for both once the real line-ups are out.</param>
public sealed record ExpectedLineupsResponse(ExpectedLineupResponse? Home, ExpectedLineupResponse? Away);

/// <param name="Lineup">The starting eleven only: no bench, and no minutes or statistics.</param>
/// <param name="BasedOn">The team's earlier match the line-up is taken from.</param>
public sealed record ExpectedLineupResponse(TeamLineupResponse Lineup, MatchResponse BasedOn);

/// <param name="Formation">E.g. "4-2-3-1": the number of outfield players per row, defence first.</param>
/// <param name="ShirtColor">"#rrggbb", or null if unknown.</param>
/// <param name="Rows">Starting eleven: the goalkeeper's row first, then defence to attack; each row from the team's own left to right.</param>
/// <param name="Bench">Substitutes, whether they came on or not.</param>
public sealed record TeamLineupResponse(
    string Formation,
    string? ShirtColor,
    IReadOnlyList<IReadOnlyList<LineupPlayerResponse>> Rows,
    IReadOnlyList<LineupPlayerResponse> Bench,
    CoachResponse? Coach = null);

/// <param name="Position">A substitute who came on has the position of the player they replaced; null if they stayed on the bench.</param>
/// <param name="CameOnAt">Match minute, e.g. "76'"; null for starters and unused substitutes.</param>
/// <param name="WentOffAt">Match minute the player was substituted off, else null.</param>
/// <param name="SentOffAt">Match minute of the player's red card, else null.</param>
/// <param name="MinutesPlayed">Null for a substitute who hasn't come on, and before kickoff.</param>
/// <param name="StatsSource">Where the detailed statistics are from if they came along with a rating; null if from the usual source.</param>
public sealed record LineupPlayerResponse(
    string Id,
    string Name,
    string ShortName,
    string? Jersey,
    PlayerPosition? Position,
    string? CameOnAt,
    string? WentOffAt,
    string? SentOffAt,
    int? MinutesPlayed,
    PlayerStatsResponse Stats,
    string? PhotoUrl = null,
    RatingSource? StatsSource = null);

/// <param name="GoalsConceded">Goals the team conceded while the player was on the pitch.</param>
public sealed record PlayerStatsResponse(
    int Goals,
    int Assists,
    int Shots,
    int ShotsOnTarget,
    int FoulsCommitted,
    int FoulsSuffered,
    int Offsides,
    int YellowCards,
    int RedCards,
    int OwnGoals,
    int Saves,
    int GoalsConceded,
    int? AccuratePasses = null,
    int? TotalPasses = null,
    int? KeyPasses = null,
    int? BigChancesCreated = null,
    int? AccurateLongBalls = null,
    int? AccurateCrosses = null,
    double? ExpectedGoals = null,
    double? ExpectedAssists = null,
    int? BigChancesMissed = null,
    int? PenaltiesMissed = null,
    int? SuccessfulDribbles = null,
    int? TotalDribbles = null,
    int? ShotsOnPost = null,
    int? TacklesWon = null,
    int? TotalTackles = null,
    int? Interceptions = null,
    int? Clearances = null,
    int? BlockedShots = null,
    int? BallRecoveries = null,
    int? DuelsWon = null,
    int? DuelsLost = null,
    int? PenaltiesConceded = null,
    int? BigChanceSaves = null,
    int? PenaltiesSaved = null,
    double? GoalsPrevented = null,
    int? HighClaims = null);

/// <param name="Players">Goalkeepers first, then defenders, midfielders and forwards; by shirt number within each.</param>
/// <param name="LastUpdatedUtc">When the squad was fetched from the data source.</param>
public sealed record SquadResponse(string TeamId, string TeamName, IReadOnlyList<SquadPlayerResponse> Players, DateTimeOffset LastUpdatedUtc);

/// <param name="Season">Appearances, goals and assists this season in the squad's league; null if unknown.</param>
public sealed record SquadPlayerResponse(
    string Id,
    string Name,
    string? Jersey,
    PlayerPosition? Position,
    int? Age,
    string? Nationality,
    string? FlagUrl,
    SquadPlayerSeasonResponse? Season,
    string? PhotoUrl = null,
    string? MarketValue = null);

public sealed record SquadPlayerSeasonResponse(int Appearances, int Goals, int Assists);

public sealed record LeagueResponse(string Code, string Name);

/// <param name="League">The league the team was found in; its page opens under this one.</param>
public sealed record TeamSearchResultResponse(LeagueResponse League, TeamResponse Team);

/// <param name="Groups">One for a plain league, several for group stages, none if the competition has no table.</param>
/// <param name="LastUpdatedUtc">When the table was fetched from the data source.</param>
public sealed record StandingsResponse(string LeagueCode, string LeagueName, IReadOnlyList<StandingsGroupResponse> Groups, DateTimeOffset LastUpdatedUtc);

public sealed record StandingsGroupResponse(string Name, IReadOnlyList<StandingsRowResponse> Rows);

/// <param name="Note">What the position means, e.g. "Champions League"; null for most rows.</param>
/// <param name="NoteColor">"#rrggbb" of that zone, or null.</param>
public sealed record StandingsRowResponse(
    int Rank,
    TeamResponse Team,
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

/// <summary>The table as it would be if the matches in play ended now, worked out by us. The official one is <see cref="StandingsResponse"/>.</summary>
/// <param name="Groups">Only those that are different from the official table.</param>
/// <param name="Counted">In play, or over and not in the official table yet.</param>
/// <param name="NotCounted">Matches it can't be told about whether the official table has them already.</param>
/// <param name="LastUpdatedUtc">When the scores were fetched from the data source.</param>
public sealed record LiveStandingsResponse(
    IReadOnlyList<LiveStandingsGroupResponse> Groups,
    IReadOnlyList<MatchResponse> Counted,
    IReadOnlyList<MatchResponse> NotCounted,
    DateTimeOffset LastUpdatedUtc);

public sealed record LiveStandingsGroupResponse(string Name, IReadOnlyList<LiveStandingsRowResponse> Rows);

/// <param name="Row">Like a row of the official table.</param>
/// <param name="Change">Places gained on the official table; negative if lost.</param>
/// <param name="IsLive">The team is playing now.</param>
public sealed record LiveStandingsRowResponse(StandingsRowResponse Row, int Change, bool IsLive);

/// <summary>Shots and corners of a match with their minutes. What isn't known is null or missing, never estimated.</summary>
/// <param name="Source">
/// "Commentary": the whole match, as the data source wrote it down. "Observed": the source only counts, so each is timed by
/// when the count went up while the server was looking. Null if it isn't known when anything happened.
/// </param>
/// <param name="Actions">In match order.</param>
/// <param name="Seen">For "Observed": the parts of the match in which the server was looking.</param>
/// <param name="LastUpdatedUtc">When the match was fetched from the data source.</param>
public sealed record MatchAnalysisResponse(
    TimelineSource? Source,
    IReadOnlyList<MatchActionResponse> Actions,
    IReadOnlyList<SeenSpanResponse> Seen,
    DateTimeOffset LastUpdatedUtc);

/// <param name="X">How far up the pitch, seen by the shooting team: 100 is the opponent's goal line. Null if unknown.</param>
/// <param name="Y">Across the pitch: 0 is the shooting team's right touchline, 100 its left.</param>
/// <param name="ExpectedGoals">0 to 1; null if the source gives none.</param>
public sealed record MatchActionResponse(
    MatchActionType Type,
    TeamSide Side,
    string Clock,
    string? Player,
    string? PlayerId,
    double? X,
    double? Y,
    bool IsPenalty,
    double? ExpectedGoals);

public sealed record SeenSpanResponse(string From, string To);

/// <summary>Both teams this season in this competition, before this match.</summary>
/// <param name="Home">Null, like <paramref name="Away"/>, if either has played too little or the competition has no table.</param>
public sealed record TeamComparisonResponse(TeamSeasonResponse? Home, TeamSeasonResponse? Away);

/// <param name="Rank">In the official table; null once the match has started, and if the teams aren't in the same table.</param>
/// <param name="AtVenue">At home for the home team, away for the away team.</param>
/// <param name="CleanSheets">Matches without conceding.</param>
/// <param name="Scoreless">Matches without scoring.</param>
/// <param name="Last">The latest five results, the newest last.</param>
public sealed record TeamSeasonResponse(
    int? Rank,
    TeamRecordResponse All,
    TeamRecordResponse AtVenue,
    int CleanSheets,
    int Scoreless,
    IReadOnlyList<MatchResult> Last);

/// <summary>How the teams of the league's tables have been doing, by the season's results.</summary>
/// <param name="Groups">None if there is no table or no result yet.</param>
public sealed record LeagueFormResponse(string LeagueCode, IReadOnlyList<LeagueFormGroupResponse> Groups, DateTimeOffset LastUpdatedUtc);

/// <param name="Teams">In the order of the official table.</param>
public sealed record LeagueFormGroupResponse(string Name, IReadOnlyList<TeamFormResponse> Teams);

/// <param name="LastTen">Fewer if there haven't been so many, like <paramref name="LastFive"/>.</param>
/// <param name="CleanSheets">Matches without conceding.</param>
/// <param name="Scoreless">Matches without scoring.</param>
/// <param name="Last">The latest five results, the newest last.</param>
public sealed record TeamFormResponse(
    TeamResponse Team,
    TeamRecordResponse All,
    TeamRecordResponse Home,
    TeamRecordResponse Away,
    TeamRecordResponse LastTen,
    TeamRecordResponse LastFive,
    int CleanSheets,
    int Scoreless,
    IReadOnlyList<MatchResult> Last);

/// <summary>A player's season in one competition, and the latest matches of it they played in.</summary>
/// <param name="Season">Nothing but zeros for whoever hasn't played in it this season.</param>
/// <param name="LastTen">Added up; fewer if there haven't been so many, like <paramref name="LastFive"/>.</param>
/// <param name="Matches">The matches of <paramref name="LastTen"/>, newest first.</param>
public sealed record PlayerFormResponse(
    string LeagueCode,
    string PlayerId,
    PlayerNumbers Season,
    PlayerNumbers LastTen,
    PlayerNumbers LastFive,
    IReadOnlyList<PlayedMatchResponse> Matches,
    DateTimeOffset LastUpdatedUtc);

/// <param name="TeamId">Whom the player played for.</param>
public sealed record PlayedMatchResponse(MatchResponse Match, string TeamId, PlayerNumbers Numbers);

public sealed record LeaderBoardsResponse(string LeagueCode, IReadOnlyList<LeaderBoardResponse> Boards, DateTimeOffset LastUpdatedUtc);

/// <param name="MinMinutes">Whoever has played less isn't on it. Null where minutes don't matter.</param>
public sealed record LeaderBoardResponse(BoardKind Kind, IReadOnlyList<BoardEntryResponse> Entries, int? MinMinutes);

/// <param name="Value">What the board is ordered by.</param>
/// <param name="Total">On a board per 90 minutes, how many there are in all.</param>
public sealed record BoardEntryResponse(
    string PlayerId,
    string PlayerName,
    TeamResponse Team,
    PlayerPosition? Position,
    double Value,
    int? Total,
    int? Minutes,
    string? PhotoUrl);

public sealed record TeamRecordResponse(int Played, int Wins, int Draws, int Losses, int GoalsFor, int GoalsAgainst);

/// <param name="Matches">Matches still to be played this month and next, soonest first.</param>
public sealed record LeagueFixturesResponse(string LeagueCode, string LeagueName, IReadOnlyList<MatchResponse> Matches, DateTimeOffset LastUpdatedUtc);

/// <summary>The matches of the teams and leagues asked for.</summary>
/// <param name="Matches">Played and to come, soonest first, each once.</param>
/// <param name="Competitions">The names of the competitions the matches belong to.</param>
/// <param name="MissingTeams">Ids of the teams whose matches couldn't be loaded this time; the rest is there.</param>
/// <param name="MissingLeagues">Codes of the leagues whose matches couldn't be loaded this time.</param>
public sealed record MatchFeedResponse(
    IReadOnlyList<MatchResponse> Matches,
    IReadOnlyList<LeagueResponse> Competitions,
    IReadOnlyList<string> MissingTeams,
    IReadOnlyList<string> MissingLeagues);

public sealed record LeagueLeadersResponse(
    string LeagueCode,
    string LeagueName,
    IReadOnlyList<LeagueLeaderResponse> Scorers,
    IReadOnlyList<LeagueLeaderResponse> Assisters,
    DateTimeOffset LastUpdatedUtc);

public sealed record LeagueLeaderResponse(
    string PlayerId,
    string PlayerName,
    TeamResponse Team,
    PlayerPosition? Position,
    int Appearances,
    int Goals,
    int Assists,
    string? PhotoUrl = null);

public sealed record CoachResponse(string Name, int? Age, string? PhotoUrl, string? Since, string? License);

public sealed record PlayerInjuryResponse(
    string Name,
    string? StartDate,
    string? EndDate,
    string? Duration,
    int? GamesMissed,
    bool IsCurrent,
    bool IsSuspension,
    AbsenceCategory Category = AbsenceCategory.Injury,
    string? Competition = null);

public sealed record PlayerTransferResponse(
    string? Season,
    string? Date,
    string? FromClub,
    string? FromClubLogoUrl,
    string? ToClub,
    string? ToClubLogoUrl,
    string? Fee,
    bool IsLoan);

public sealed record PlayerSeasonHistoryResponse(
    string Season,
    int Appearances,
    int Starts,
    int Goals,
    int Assists,
    int YellowCards,
    int RedCards);

/// <param name="StandingSummary">E.g. "3rd in Turkish Super Lig"; null if the competition has no table.</param>
/// <param name="Stadium">Null if unknown, and for national teams.</param>
/// <param name="RecentMatches">This season's played matches in all competitions, newest first.</param>
/// <param name="UpcomingMatches">Every scheduled match in all competitions, soonest first.</param>
/// <param name="Competitions">Names of the competitions those matches belong to; not all of them are followed.</param>
public sealed record TeamProfileResponse(
    string LeagueCode,
    TeamResponse Team,
    bool IsNationalTeam,
    string? StandingSummary,
    string? Stadium,
    string? StadiumCity,
    IReadOnlyList<MatchResponse> RecentMatches,
    IReadOnlyList<MatchResponse> UpcomingMatches,
    IReadOnlyList<LeagueResponse> Competitions,
    DateTimeOffset LastUpdatedUtc,
    CoachResponse? Coach = null,
    string? MarketValue = null);

/// <param name="FlagUrl">Picture of the country's flag, or null.</param>
/// <param name="Team">The player's club, or null if unknown.</param>
/// <param name="Competitions">This season, one entry per competition, the player's main league first.</param>
public sealed record PlayerProfileResponse(
    string Id,
    string Name,
    string? Jersey,
    PlayerPosition? Position,
    string? Nationality,
    string? FlagUrl,
    int? Age,
    int? HeightCm,
    TeamResponse? Team,
    IReadOnlyList<PlayerCompetitionStatsResponse> Competitions,
    DateTimeOffset LastUpdatedUtc,
    string? PhotoUrl = null,
    string? PreferredFoot = null,
    string? MarketValue = null,
    string? ContractUntil = null,
    IReadOnlyList<PlayerInjuryResponse>? Injuries = null,
    IReadOnlyList<PlayerTransferResponse>? Transfers = null,
    IReadOnlyList<PlayerSeasonHistoryResponse>? SeasonHistory = null);

/// <param name="LeagueCode">E.g. "tur.1", or null if unknown; not necessarily a followed league.</param>
/// <param name="TeamName">The team played for there: the club, or the national team.</param>
/// <param name="SubstituteAppearances">Known for the player's main league only; null elsewhere.</param>
/// <param name="CleanSheets">Goalkeepers only, like Saves and GoalsConceded; null for everyone else.</param>
public sealed record PlayerCompetitionStatsResponse(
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

/// <summary>SignalR "MatchUpdated" payload: the full new match state plus what changed (e.g. to animate a goal).</summary>
/// <remarks>Both flags false means only the clock moved.</remarks>
public sealed record MatchUpdatedMessage(MatchResponse Match, bool ScoreChanged, bool StatusChanged);

/// <summary>SignalR "MatchListChanged" payload: which day of which league has to be loaded again.</summary>
/// <param name="Date">An Istanbul date.</param>
public sealed record MatchListChangedMessage(string LeagueCode, DateOnly Date);

public static class ContractMappings
{
    public static MatchDayResponse ToResponse(this MatchDay day) => new(
        day.Date, day.Scoreboards.Select(ToResponse).ToList(), day.Completeness, day.MissingLeagues, day.Version);

    public static MatchFeedResponse ToResponse(this MatchFeed feed) => new(
        feed.Matches.Select(ToResponse).ToList(),
        feed.Competitions.Select(league => new LeagueResponse(league.Code, league.Name)).ToList(),
        feed.MissingTeams,
        feed.MissingLeagues);

    public static LeagueMatchesResponse ToResponse(this ScoreboardSnapshot snapshot) => new(
        snapshot.Scoreboard.League.Code,
        snapshot.Scoreboard.League.Name,
        snapshot.FetchedAtUtc,
        snapshot.Scoreboard.Matches.Select(ToResponse).ToList());

    public static MatchResponse ToResponse(this Match match) => new(
        match.Id,
        match.LeagueCode,
        IstanbulTime.ToIstanbul(match.KickoffUtc),
        match.Status,
        match.Clock,
        ToResponse(match.HomeTeam),
        ToResponse(match.AwayTeam),
        match.Score is { } s ? new ScoreResponse(s.Home, s.Away) : null,
        match.Venue,
        match.Odds is { } o ? new OddsResponse(o.Home, o.Draw, o.Away, o.Favorite, o.Provider) : null,
        match.IsTimeSet);

    public static MatchDetailResponse ToResponse(this MatchDetailSnapshot snapshot) => new(
        snapshot.Detail.Match.ToResponse(),
        snapshot.Detail.Events.Select(e => new MatchEventResponse(e.Type, e.Clock, e.Side, e.Player, e.RelatedPlayer, e.PlayerId, e.RelatedPlayerId)).ToList(),
        snapshot.Detail.Stats.Select(s => new MatchStatResponse(s.Type, s.Home, s.Away)).ToList(),
        snapshot.Detail.Lineups is { } lineups ? new MatchLineupsResponse(ToResponse(lineups.Home), ToResponse(lineups.Away)) : null,
        snapshot.Detail.Info is { } info ? new MatchInfoResponse(info.Venue, info.City, info.Country, info.Referee, info.Attendance) : null,
        (snapshot.Detail.PreviousMeetings ?? []).Select(m => new PreviousMeetingResponse(
            m.Id, IstanbulTime.ToIstanbul(m.KickoffUtc), m.Competition, ToResponse(m.HomeTeam), ToResponse(m.AwayTeam),
            new ScoreResponse(m.Score.Home, m.Score.Away))).ToList(),
        snapshot.FetchedAtUtc,
        snapshot.Detail.Ratings is { } ratings ? ToResponse(ratings) : null,
        snapshot.Detail.Momentum is { } momentum ? ToResponse(momentum) : null,
        snapshot.Detail.NoRatings);

    private static MomentumResponse ToResponse(MatchMomentum momentum) => new(
        AttackMomentum.Version,
        momentum.Source,
        momentum.Halves.Select(half => new MomentumHalfResponse(half.After, half.Regular, half.Home, half.Away)).ToList(),
        momentum.Actions.Select(a => new MomentumActionResponse(a.Type, a.Side, a.Clock, a.Player, a.IsPenalty)).ToList(),
        momentum.HasPossession);

    private static MatchRatingsResponse ToResponse(MatchRatings ratings) => new(
        ratings.Source,
        ratings.Source == RatingSource.CanliSkor ? CanliSkorRating.Version : null,
        ratings.UpdatedAtUtc,
        ratings.IsFinal,
        ratings.BestPlayerId,
        ratings.ByPlayer.ToDictionary(player => player.Key, player => new PlayerRatingResponse(
            player.Value.Value,
            player.Value.History.Select(point => (IReadOnlyList<decimal>)[point.Minute, point.Value]).ToList(),
            player.Value.Parts?.Select(part => new RatingPartResponse(part.Kind, part.Value)).ToList())));

    public static ExpectedLineupsResponse ToResponse(this ExpectedLineups expected) => new(
        expected.Home is { } home ? new ExpectedLineupResponse(ToResponse(home.Lineup), home.BasedOn.ToResponse()) : null,
        expected.Away is { } away ? new ExpectedLineupResponse(ToResponse(away.Lineup), away.BasedOn.ToResponse()) : null);

    public static SquadResponse ToResponse(this SquadSnapshot snapshot) => new(
        snapshot.Squad.TeamId,
        snapshot.Squad.TeamName,
        snapshot.Squad.Players.Select(p => new SquadPlayerResponse(
            p.Id, p.Name, p.Jersey, p.Position, p.Age, p.Nationality, p.FlagUrl,
            p.Season is null ? null : new SquadPlayerSeasonResponse(p.Season.Appearances, p.Season.Goals, p.Season.Assists),
            p.PhotoUrl,
            p.MarketValue)).ToList(),
        snapshot.FetchedAtUtc);

    public static StandingsResponse ToResponse(this Timestamped<LeagueStandings> entry) => new(
        entry.Value.LeagueCode,
        entry.Value.LeagueName,
        entry.Value.Groups.Select(g => new StandingsGroupResponse(
            g.Name,
            g.Rows.Select(ToResponse).ToList())).ToList(),
        entry.FetchedAtUtc);

    private static StandingsRowResponse ToResponse(StandingsRow r) => new(
        r.Rank, ToResponse(r.Team), r.Played, r.Wins, r.Draws, r.Losses,
        r.GoalsFor, r.GoalsAgainst, r.GoalDifference, r.Points, r.Note, r.NoteColor);

    public static LiveStandingsResponse ToResponse(this Timestamped<LiveStandings> entry) => new(
        entry.Value.Groups.Select(g => new LiveStandingsGroupResponse(
            g.Name,
            g.Rows.Select(r => new LiveStandingsRowResponse(ToResponse(r.Row), r.Change, r.IsLive)).ToList())).ToList(),
        entry.Value.Counted.Select(ToResponse).ToList(),
        entry.Value.NotCounted.Select(ToResponse).ToList(),
        entry.FetchedAtUtc);

    public static MatchAnalysisResponse ToResponse(this MatchAnalysis analysis) => new(
        analysis.Timeline?.Source,
        analysis.Timeline?.Actions
            .Select(a => new MatchActionResponse(a.Type, a.Side, a.Clock, a.Player, a.PlayerId, a.X, a.Y, a.IsPenalty, a.ExpectedGoals))
            .ToList() ?? [],
        analysis.Timeline?.Seen.Select(s => new SeenSpanResponse(s.From, s.To)).ToList() ?? [],
        analysis.UpdatedUtc);

    public static TeamComparisonResponse ToResponse(this TeamComparison? comparison)
    {
        static TeamSeasonResponse Of(TeamSeason s) => new(s.Rank, ToResponse(s.All), ToResponse(s.AtVenue), s.CleanSheets, s.Scoreless, s.Last);

        return comparison is null ? new(null, null) : new(Of(comparison.Home), Of(comparison.Away));
    }

    private static TeamRecordResponse ToResponse(TeamRecord r) => new(r.Played, r.Wins, r.Draws, r.Losses, r.GoalsFor, r.GoalsAgainst);

    public static LeagueFormResponse ToResponse(this Timestamped<LeagueForm> entry) => new(
        entry.Value.LeagueCode,
        [.. entry.Value.Groups.Select(group => new LeagueFormGroupResponse(group.Name, [.. group.Teams.Select(t => new TeamFormResponse(
            ToResponse(t.Team), ToResponse(t.All), ToResponse(t.Home), ToResponse(t.Away), ToResponse(t.LastTen), ToResponse(t.LastFive),
            t.CleanSheets, t.Scoreless, t.Last))]))],
        entry.FetchedAtUtc);

    public static PlayerFormResponse ToResponse(this Timestamped<PlayerForm> entry) => new(
        entry.Value.LeagueCode,
        entry.Value.PlayerId,
        entry.Value.Season,
        entry.Value.LastTen,
        entry.Value.LastFive,
        [.. entry.Value.Matches.Select(played => new PlayedMatchResponse(ToResponse(played.Match), played.TeamId, played.Numbers))],
        entry.FetchedAtUtc);

    public static LeaderBoardsResponse ToResponse(this Timestamped<LeaderBoards> entry) => new(
        entry.Value.LeagueCode,
        [.. entry.Value.Boards.Select(board => new LeaderBoardResponse(
            board.Kind,
            [.. board.Entries.Select(e => new BoardEntryResponse(e.PlayerId, e.PlayerName, ToResponse(e.Team), e.Position, e.Value, e.Total, e.Minutes, e.PhotoUrl))],
            board.MinMinutes))],
        entry.FetchedAtUtc);

    public static TeamSearchResultResponse ToResponse(this TeamSearchResult result) => new(
        new LeagueResponse(result.League.Code, result.League.Name),
        ToResponse(result.Team));

    public static LeagueFixturesResponse ToResponse(this Timestamped<LeagueFixtures> entry) => new(
        entry.Value.LeagueCode,
        entry.Value.LeagueName,
        entry.Value.Matches.Select(ToResponse).ToList(),
        entry.FetchedAtUtc);

    public static LeagueLeadersResponse ToResponse(this Timestamped<LeagueLeaders> entry) => new(
        entry.Value.LeagueCode,
        entry.Value.LeagueName,
        entry.Value.Scorers.Select(ToResponse).ToList(),
        entry.Value.Assisters.Select(ToResponse).ToList(),
        entry.FetchedAtUtc);

    private static LeagueLeaderResponse ToResponse(LeagueLeader leader) => new(
        leader.PlayerId,
        leader.PlayerName,
        ToResponse(leader.Team),
        leader.Position,
        leader.Appearances,
        leader.Goals,
        leader.Assists,
        leader.PhotoUrl);

    public static TeamProfileResponse ToResponse(this Timestamped<TeamProfile> entry) => new(
        entry.Value.LeagueCode,
        ToResponse(entry.Value.Team),
        entry.Value.IsNationalTeam,
        entry.Value.StandingSummary,
        entry.Value.Stadium,
        entry.Value.StadiumCity,
        entry.Value.RecentMatches.Select(ToResponse).ToList(),
        entry.Value.UpcomingMatches.Select(ToResponse).ToList(),
        entry.Value.Competitions.Select(l => new LeagueResponse(l.Code, l.Name)).ToList(),
        entry.FetchedAtUtc,
        entry.Value.Coach is { } coach ? new CoachResponse(coach.Name, coach.Age, coach.PhotoUrl, coach.Since, coach.License) : null,
        entry.Value.MarketValue);

    public static PlayerProfileResponse ToResponse(this Timestamped<PlayerProfile> entry) => new(
        entry.Value.Id,
        entry.Value.Name,
        entry.Value.Jersey,
        entry.Value.Position,
        entry.Value.Nationality,
        entry.Value.FlagUrl,
        entry.Value.Age,
        entry.Value.HeightCm,
        entry.Value.Team is { } team ? ToResponse(team) : null,
        entry.Value.Competitions.Select(c => new PlayerCompetitionStatsResponse(
            c.Name, c.LeagueCode, c.TeamName, c.Starts, c.SubstituteAppearances, c.Goals, c.Assists, c.Shots, c.ShotsOnTarget,
            c.YellowCards, c.RedCards, c.FoulsCommitted, c.FoulsSuffered, c.Offsides, c.CleanSheets, c.Saves, c.GoalsConceded)).ToList(),
        entry.FetchedAtUtc,
        entry.Value.PhotoUrl,
        entry.Value.PreferredFoot,
        entry.Value.MarketValue,
        entry.Value.ContractUntil,
        entry.Value.Injuries?.Select(i => new PlayerInjuryResponse(
            i.Name, i.StartDate, i.EndDate, i.Duration, i.GamesMissed, i.IsCurrent, i.IsSuspension, i.Category, i.Competition)).ToList(),
        entry.Value.Transfers?.Select(t => new PlayerTransferResponse(
            t.Season, t.Date, t.FromClub, t.FromClubLogoUrl, t.ToClub, t.ToClubLogoUrl, t.Fee, t.IsLoan)).ToList(),
        entry.Value.SeasonHistory?.Select(s => new PlayerSeasonHistoryResponse(
            s.Season, s.Appearances, s.Starts, s.Goals, s.Assists, s.YellowCards, s.RedCards)).ToList());

    public static MatchUpdatedMessage ToMessage(this MatchChange change) => new(
        change.Match.ToResponse(),
        change.Kinds.HasFlag(MatchChangeKind.Score),
        change.Kinds.HasFlag(MatchChangeKind.Status));

    public static TeamResponse ToResponse(this Team team) => new(team.Id, team.Name, team.ShortName, team.LogoUrl);

    private static TeamLineupResponse ToResponse(TeamLineup lineup) => new(
        lineup.Formation,
        lineup.ShirtColor,
        lineup.Rows.Select(row => (IReadOnlyList<LineupPlayerResponse>)row.Select(ToResponse).ToList()).ToList(),
        lineup.Bench.Select(ToResponse).ToList(),
        lineup.Coach is { } coach ? new CoachResponse(coach.Name, coach.Age, coach.PhotoUrl, coach.Since, coach.License) : null);

    private static LineupPlayerResponse ToResponse(LineupPlayer player) => new(
        player.Id,
        player.Name,
        player.ShortName,
        player.Jersey,
        player.Position,
        player.CameOnAt,
        player.WentOffAt,
        player.SentOffAt,
        player.MinutesPlayed,
        ToResponse(player.Stats),
        player.PhotoUrl,
        player.StatsFrom);

    private static PlayerStatsResponse ToResponse(PlayerMatchStats s) => new(
        s.Goals, s.Assists, s.Shots, s.ShotsOnTarget, s.FoulsCommitted, s.FoulsSuffered,
        s.Offsides, s.YellowCards, s.RedCards, s.OwnGoals, s.Saves, s.GoalsConceded,
        s.AccuratePasses, s.TotalPasses, s.KeyPasses, s.BigChancesCreated,
        s.AccurateLongBalls, s.AccurateCrosses, s.ExpectedGoals, s.ExpectedAssists,
        s.BigChancesMissed, s.PenaltiesMissed, s.SuccessfulDribbles, s.TotalDribbles,
        s.ShotsOnPost, s.TacklesWon, s.TotalTackles, s.Interceptions,
        s.Clearances, s.BlockedShots, s.BallRecoveries, s.DuelsWon, s.DuelsLost,
        s.PenaltiesConceded, s.BigChanceSaves, s.PenaltiesSaved, s.GoalsPrevented, s.HighClaims);
}
