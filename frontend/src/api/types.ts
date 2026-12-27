// Mirrors backend/src/CanliSkor.Api/Contracts/MatchResponses.cs.

export type MatchStatus = 'Scheduled' | 'Live' | 'HalfTime' | 'Finished' | 'Postponed' | 'Cancelled'

export interface Team {
  id: string
  name: string
  shortName: string
  logoUrl: string | null
}

export interface Score {
  home: number
  away: number
}

export interface Match {
  id: string
  leagueCode: string
  /** Istanbul time with offset, e.g. "2026-10-09T20:00:00+03:00". */
  kickoff: string
  status: MatchStatus
  /** e.g. "67'" or "90'+4'"; null before kickoff. */
  clock: string | null
  homeTeam: Team
  awayTeam: Team
  score: Score | null
  /** The stadium, or null if unknown. */
  venue: string | null
  /** Null if no odds are posted for the match. */
  odds: Odds | null
}

/** Decimal 1X2 odds: what one unit staked pays back, e.g. 1.22 / 6.00 / 10.50. */
export interface Odds {
  home: number
  draw: number
  away: number
  /** The team the market favours; null if both are priced the same. */
  favorite: 'Home' | 'Away' | null
  /** The bookmaker, e.g. "DraftKings". */
  provider: string | null
}

export interface LeagueMatches {
  code: string
  name: string
  lastUpdatedUtc: string
  matches: Match[]
}

/** Loading: the server has just started and hasn't got every league yet. Partial: some can't be had right now. */
export type DayCompleteness = 'Loading' | 'Partial' | 'Complete'

export interface MatchDay {
  date: string
  leagues: LeagueMatches[]
  /** Only a complete day without matches is a day without matches. */
  completeness: DayCompleteness
  /** Codes of the leagues whose matches aren't in the list, though there may be some. */
  missingLeagues: string[]
  /** The same as long as nothing in the day has changed. */
  version: string
}

/**
 * PenaltyMissed: saved, wide or off the woodwork; its side is the team that took it. PenaltyAwarded: a penalty
 * given, for the server's notifications; the timeline leaves it out (the penalty itself follows). PenaltyCancelled: a
 * penalty VAR took back, also for the notifications only; its side is the team it was for.
 */
export type MatchEventType =
  | 'Goal' | 'PenaltyGoal' | 'OwnGoal' | 'YellowCard' | 'RedCard' | 'Substitution' | 'PenaltyMissed' | 'PenaltyAwarded' | 'PenaltyCancelled'

export interface MatchEvent {
  type: MatchEventType
  /** e.g. "57'" or "45'+2'". */
  clock: string
  /** The team the event counts for; an own goal counts for the team that benefits. */
  side: 'Home' | 'Away'
  /** Scorer, booked player, or the player coming on. */
  player: string | null
  /** Assist provider, or the player going off. */
  relatedPlayer: string | null
  /** Ids for the players' profiles; null if unknown. */
  playerId: string | null
  relatedPlayerId: string | null
}

/** Who set up a goal. */
export interface MatchAssist {
  name: string
  /** Null if the player's profile can't be opened. */
  playerId: string | null
}

export type MatchStatType =
  | 'Possession'
  | 'Shots'
  | 'ShotsOnTarget'
  | 'BlockedShots'
  | 'Corners'
  | 'Offsides'
  | 'TotalPasses'
  | 'AccuratePasses'
  | 'PassAccuracy'
  | 'Crosses'
  | 'LongBalls'
  | 'Tackles'
  | 'Interceptions'
  | 'Clearances'
  | 'Fouls'
  | 'YellowCards'
  | 'RedCards'
  | 'Saves'

export interface MatchStat {
  type: MatchStatType
  /** Possession is a percentage; everything else a count. */
  home: number
  away: number
}

export interface MatchDetail {
  match: Match
  events: MatchEvent[]
  /** Empty before kickoff. */
  stats: MatchStat[]
  /** Null until both line-ups are announced. */
  lineups: MatchLineups | null
  /** Stadium, referee and crowd; null if none of it is known. */
  info: MatchInfo | null
  /** The two teams' latest finished matches against each other (five at most), newest first. */
  previousMeetings: PreviousMeeting[]
  lastUpdatedUtc: string
}

/** Each part is null when unknown. */
export interface MatchInfo {
  venue: string | null
  city: string | null
  country: string | null
  referee: string | null
  attendance: number | null
}

export interface PreviousMeeting {
  id: string
  /** Istanbul time with offset. */
  kickoff: string
  /** e.g. "2025-26 English Premier League"; null if unknown. */
  competition: string | null
  homeTeam: Team
  awayTeam: Team
  score: Score
}

export interface MatchLineups {
  home: TeamLineup
  away: TeamLineup
}

export interface TeamLineup {
  /** e.g. "4-2-3-1". */
  formation: string
  /** "#rrggbb", or null if unknown. */
  shirtColor: string | null
  /** Starting eleven: the goalkeeper's row first, then defence to attack; each row from the team's own left to right. */
  rows: LineupPlayer[][]
  /** Substitutes, whether they came on or not. */
  bench: LineupPlayer[]
  coach?: CoachInfo | null
}

/** Possible line-ups before the real ones are announced: each team as it started its last match. */
export interface ExpectedLineups {
  /** Null if nothing is known for the team, and for both once the real line-ups are out. */
  home: ExpectedLineup | null
  away: ExpectedLineup | null
}

export interface ExpectedLineup {
  /** The starting eleven only: no bench, and no minutes or statistics. */
  lineup: TeamLineup
  /** The team's earlier match the line-up is taken from. */
  basedOn: Match
}

export type PlayerPosition = 'Goalkeeper' | 'Defender' | 'Midfielder' | 'Forward'

export interface LineupPlayer {
  id: string
  name: string
  /** e.g. "G. Orban". */
  shortName: string
  jersey: string | null
  /** A substitute who came on has the position of the player they replaced; null if they stayed on the bench. */
  position: PlayerPosition | null
  /** Match minute, e.g. "76'"; null for starters and unused substitutes. */
  cameOnAt: string | null
  wentOffAt: string | null
  sentOffAt: string | null
  minutesPlayed: number | null
  stats: PlayerStats
  photoUrl?: string | null
}

export interface PlayerStats {
  goals: number
  assists: number
  shots: number
  shotsOnTarget: number
  foulsCommitted: number
  foulsSuffered: number
  offsides: number
  yellowCards: number
  redCards: number
  ownGoals: number
  saves: number
  /** Goals the team conceded while the player was on the pitch. */
  goalsConceded: number
  accuratePasses?: number | null
  totalPasses?: number | null
  keyPasses?: number | null
  bigChancesCreated?: number | null
  accurateLongBalls?: number | null
  accurateCrosses?: number | null
  expectedGoals?: number | null
  expectedAssists?: number | null
  bigChancesMissed?: number | null
  penaltiesMissed?: number | null
  successfulDribbles?: number | null
  totalDribbles?: number | null
  shotsOnPost?: number | null
  tacklesWon?: number | null
  totalTackles?: number | null
  interceptions?: number | null
  clearances?: number | null
  blockedShots?: number | null
  ballRecoveries?: number | null
  duelsWon?: number | null
  duelsLost?: number | null
  penaltiesConceded?: number | null
  bigChanceSaves?: number | null
  penaltiesSaved?: number | null
  goalsPrevented?: number | null
  highClaims?: number | null
}

export interface Competition {
  code: string
  name: string
}

export interface Standings {
  leagueCode: string
  leagueName: string
  /** One for a plain league, several for group stages, none if the competition has no table. */
  groups: StandingsGroup[]
  lastUpdatedUtc: string
}

export interface StandingsGroup {
  name: string
  rows: StandingsRow[]
}

export interface StandingsRow {
  rank: number
  team: Team
  played: number
  wins: number
  draws: number
  losses: number
  goalsFor: number
  goalsAgainst: number
  goalDifference: number
  points: number
  /** What the position means, e.g. "Champions League". */
  note: string | null
  /** "#rrggbb" of that zone. */
  noteColor: string | null
}

export interface CoachInfo {
  name: string
  age: number | null
  photoUrl: string | null
  since: string | null
  license: string | null
}

export type AbsenceCategory = 'Injury' | 'RedCardSuspension' | 'YellowCardSuspension' | 'Absence'

export interface PlayerInjury {
  name: string
  startDate: string | null
  endDate: string | null
  duration: string | null
  gamesMissed: number | null
  isCurrent: boolean
  isSuspension: boolean
  category?: AbsenceCategory
  competition?: string | null
}

export interface PlayerTransfer {
  season: string | null
  date: string | null
  fromClub: string | null
  fromClubLogoUrl: string | null
  toClub: string | null
  toClubLogoUrl: string | null
  fee: string | null
  isLoan: boolean
}

export interface PlayerSeasonHistory {
  season: string
  appearances: number
  starts: number
  goals: number
  assists: number
  yellowCards: number
  redCards: number
}

export interface TeamProfile {
  leagueCode: string
  team: Team
  isNationalTeam: boolean
  /** e.g. "3rd in Turkish Super Lig"; null if the competition has no table. */
  standingSummary: string | null
  /** Null if unknown, and for national teams. */
  stadium: string | null
  stadiumCity: string | null
  /** This season's played matches in all competitions, newest first. */
  recentMatches: Match[]
  /** Every scheduled match in all competitions, soonest first. */
  upcomingMatches: Match[]
  /** Names of the competitions those matches belong to; not all of them are followed. */
  competitions: Competition[]
  lastUpdatedUtc: string
  coach?: CoachInfo | null
  marketValue?: string | null
}

/** A team found by name, with the league it was found in (its page opens under that one). */
export interface TeamSearchResult {
  league: Competition
  team: Team
}

export interface LeagueFixtures {
  leagueCode: string
  leagueName: string
  /** Matches still to be played this month and next, soonest first. */
  matches: Match[]
  lastUpdatedUtc: string
}

export interface LeagueLeader {
  playerId: string
  playerName: string
  team: Team
  position: PlayerPosition | null
  appearances: number
  goals: number
  assists: number
  photoUrl?: string | null
}

export interface LeagueLeaders {
  leagueCode: string
  leagueName: string
  scorers: LeagueLeader[]
  assisters: LeagueLeader[]
  lastUpdatedUtc: string
}

export interface Squad {
  teamId: string
  teamName: string
  /** Goalkeepers first, then defenders, midfielders and forwards; by shirt number within each. */
  players: SquadPlayer[]
  lastUpdatedUtc: string
}

export interface SquadPlayer {
  id: string
  name: string
  jersey: string | null
  position: PlayerPosition | null
  age: number | null
  /** Country name, e.g. "Türkiye". */
  nationality: string | null
  flagUrl: string | null
  /** This season in the squad's league; null if the data source has no numbers for the player. */
  season: SquadPlayerSeason | null
  photoUrl?: string | null
  marketValue?: string | null
}

export interface SquadPlayerSeason {
  /** Matches played in, from the start or as a substitute. */
  appearances: number
  goals: number
  assists: number
}

export interface PlayerProfile {
  id: string
  name: string
  jersey: string | null
  position: PlayerPosition | null
  /** Country name, e.g. "Germany". */
  nationality: string | null
  flagUrl: string | null
  age: number | null
  heightCm: number | null
  /** The player's club. */
  team: Team | null
  /** This season, one entry per competition, the player's main league first. */
  competitions: PlayerCompetitionStats[]
  lastUpdatedUtc: string
  photoUrl?: string | null
  preferredFoot?: string | null
  marketValue?: string | null
  contractUntil?: string | null
  injuries?: PlayerInjury[] | null
  transfers?: PlayerTransfer[] | null
  seasonHistory?: PlayerSeasonHistory[] | null
}

export interface PlayerCompetitionStats {
  /** e.g. "2026-27 Turkish Super Lig". */
  name: string
  leagueCode: string | null
  /** The team played for there: the club, or the national team. */
  teamName: string | null
  starts: number
  /** Known for the player's main league only. */
  substituteAppearances: number | null
  goals: number
  assists: number
  shots: number
  shotsOnTarget: number
  yellowCards: number
  redCards: number
  foulsCommitted: number
  foulsSuffered: number
  offsides: number
  /** Goalkeepers only, like saves and goalsConceded; null for everyone else. */
  cleanSheets: number | null
  saves: number | null
  goalsConceded: number | null
}

/** SignalR "MatchUpdated" payload. Both flags false means only the clock moved. */
export interface MatchUpdatedMessage {
  match: Match
  scoreChanged: boolean
  statusChanged: boolean
}

/** The matches of a league and day are others than before: one was added, moved or called off. */
export interface MatchListChangedMessage {
  leagueCode: string
  date: string
}

/** What the matches of several favourites are asked for with, and what comes back. */
export interface MatchFeedRequest {
  teams: { leagueCode: string; teamId: string }[]
  leagues: string[]
}

export interface MatchFeed {
  matches: Match[]
  competitions: Competition[]
  /** Ids of the teams and codes of the leagues whose matches couldn't be had. */
  missingTeams: string[]
  missingLeagues: string[]
}

export const isInPlay = (status: MatchStatus) => status === 'Live' || status === 'HalfTime'
