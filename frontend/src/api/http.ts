import type { Dictionary } from '../i18n/en'
import { apiUrl } from './base'
import type { BoardGroup, Competition, ExpectedLineups, LeaderBoards, LeagueFixtures, LeagueForm, LeagueLeaders, LeagueMatches, LiveStandings, MatchAnalysis, MatchDay, MatchDetail, MatchFeed, MatchFeedRequest, PlayerForm, PlayerProfile, PlayersAnswer, Squad, Standings, TeamComparison, TeamProfile, TeamSearchResult } from './types'

export type ApiErrorCode = 'timeout' | 'offline' | 'rateLimited' | 'unavailable' | 'notFound' | 'http'

export class ApiError extends Error {
  readonly code: ApiErrorCode
  readonly status?: number

  constructor(code: ApiErrorCode, message: string, status?: number) {
    super(message)
    this.name = 'ApiError'
    this.code = code
    this.status = status
  }
}

export function isAbortError(error: unknown): boolean {
  return error instanceof DOMException && error.name === 'AbortError'
}

export function describeError(error: unknown, t: Dictionary): string {
  if (error instanceof ApiError) {
    switch (error.code) {
      case 'timeout': return t.errors.timeout
      case 'offline': return t.errors.offline
      case 'rateLimited': return t.errors.rateLimited
      case 'unavailable': return t.errors.unavailable
      case 'notFound': return t.errors.notFound
      default: return t.errors.generic
    }
  }
  return t.errors.offline
}

/** How long the server wants to be left alone (Retry-After, in seconds or as a date); null if it doesn't say. */
export function retryAfterOf(response: Pick<Response, 'headers'>): number | null {
  const value = response.headers.get('Retry-After')
  if (!value) return null
  const ms = /^\d+$/.test(value) ? Number(value) * 1_000 : Date.parse(value) - Date.now()
  return Number.isFinite(ms) ? Math.max(0, ms) : null
}

/** Generous enough for Render's free-plan cold start while still preventing requests from hanging forever. */
const DefaultTimeoutMs = 30_000

export const getJson = <T>(url: string, signal?: AbortSignal) => requestJson<T>(url, {}, signal)

/** For questions too long for an address. Like getJson it only asks and changes nothing. */
const askJson = <T>(url: string, question: object, signal?: AbortSignal) =>
  requestJson<T>(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(question) }, signal)

async function requestJson<T>(url: string, init: RequestInit, signal?: AbortSignal): Promise<T> {
  const what = `${init.method ?? 'GET'} ${url}`
  const controller = new AbortController()
  let timedOut = false
  const timer = setTimeout(() => {
    timedOut = true
    controller.abort()
  }, DefaultTimeoutMs)

  const onAbort = () => controller.abort()
  if (signal) {
    if (signal.aborted) {
      clearTimeout(timer)
      throw new DOMException('Aborted', 'AbortError')
    }
    signal.addEventListener('abort', onAbort, { once: true })
  }

  try {
    const response = await fetch(apiUrl(url), { ...init, signal: controller.signal })
    if (!response.ok) {
      const code: ApiErrorCode = response.status === 429 ? 'rateLimited'
        : response.status === 503 ? 'unavailable'
        : response.status === 404 ? 'notFound'
        : 'http'
      throw new ApiError(code, `${what} failed with ${response.status}`, response.status)
    }
    // For a question whose answer can be "nothing"; its type then says so.
    if (response.status === 204) return null as T
    try {
      return await response.json() as T
    } catch {
      throw new ApiError('http', `${what} returned invalid JSON`)
    }
  } catch (e) {
    if (e instanceof ApiError) throw e
    if (timedOut) throw new ApiError('timeout', `${what} timed out`)
    if (isAbortError(e)) throw e
    throw new ApiError('offline', e instanceof Error ? e.message : String(e))
  } finally {
    clearTimeout(timer)
    signal?.removeEventListener('abort', onAbort)
  }
}

export const getLeagues = (signal?: AbortSignal) => getJson<string[]>('/api/leagues', signal)
/** A date (YYYY-MM-DD, Istanbul) within a week of today; omitted means today. */
export const getDay = (date?: string, signal?: AbortSignal) =>
  getJson<MatchDay>(date ? `/api/matches?date=${date}` : '/api/matches', signal)
/** Includes yesterday's games still running past midnight, which /api/matches doesn't. */
export const getLive = (signal?: AbortSignal) => getJson<LeagueMatches[]>('/api/matches/live', signal)
/** The season's matches of many teams and leagues at once, each match once. What couldn't be had is named in the answer. */
export const getMatchFeed = (wanted: MatchFeedRequest, signal?: AbortSignal) => askJson<MatchFeed>('/api/matches/feed', wanted, signal)
/** Who these players are and play for now. At most ten at once; without any it only says whether there are ratings. */
export const getPlayers = (players: { playerId: string; leagueCode: string }[], signal?: AbortSignal) =>
  askJson<PlayersAnswer>('/api/players', { players }, signal)
/** Goals, cards, substitutions and team statistics of one match. */
export const getMatchDetail = (leagueCode: string, matchId: string, signal?: AbortSignal) =>
  getJson<MatchDetail>(`/api/leagues/${encodeURIComponent(leagueCode)}/matches/${encodeURIComponent(matchId)}`, signal)
/** Shots and corners of one match with their minutes, and their places and expected goals where the source has them. */
export const getMatchAnalysis = (leagueCode: string, matchId: string, signal?: AbortSignal) =>
  getJson<MatchAnalysis>(`/api/leagues/${encodeURIComponent(leagueCode)}/matches/${encodeURIComponent(matchId)}/analysis`, signal)
/** Both teams' season before a match. */
export const getTeamComparison = (leagueCode: string, matchId: string, signal?: AbortSignal) =>
  getJson<TeamComparison>(`/api/leagues/${encodeURIComponent(leagueCode)}/matches/${encodeURIComponent(matchId)}/comparison`, signal)
/** How the teams may line up, for a match that hasn't announced its line-ups. */
export const getExpectedLineups = (leagueCode: string, matchId: string, signal?: AbortSignal) =>
  getJson<ExpectedLineups>(`/api/leagues/${encodeURIComponent(leagueCode)}/matches/${encodeURIComponent(matchId)}/expected-lineups`, signal)
/** A team's squad for the current season. */
export const getSquad = (leagueCode: string, teamId: string, signal?: AbortSignal) =>
  getJson<Squad>(`/api/leagues/${encodeURIComponent(leagueCode)}/teams/${encodeURIComponent(teamId)}/squad`, signal)

// Followed competitions rarely change during a session; keep a short client cache to avoid repeated fetches across pages.
const CompetitionsCacheMs = 5 * 60_000
let cachedCompetitions: { data: Competition[]; expiresAt: number } | null = null

/** Followed competitions with their names, in display order. */
export async function getCompetitions(signal?: AbortSignal): Promise<Competition[]> {
  if (cachedCompetitions && Date.now() < cachedCompetitions.expiresAt) {
    return cachedCompetitions.data
  }
  const data = await getJson<Competition[]>('/api/competitions', signal)
  cachedCompetitions = { data, expiresAt: Date.now() + CompetitionsCacheMs }
  return data
}
/** A competition's table; no groups if it has none. */
export const getStandings = (leagueCode: string, signal?: AbortSignal) =>
  getJson<Standings>(`/api/leagues/${encodeURIComponent(leagueCode)}/standings`, signal)
/** The table with the matches in play as they stand; null if there is nothing to add to the official one. */
export const getLiveStandings = (leagueCode: string, signal?: AbortSignal) =>
  getJson<LiveStandings | null>(`/api/leagues/${encodeURIComponent(leagueCode)}/standings/live`, signal)
/** The teams of a competition's tables by the season's results: at home, away and lately. */
export const getLeagueForm = (leagueCode: string, signal?: AbortSignal) =>
  getJson<LeagueForm>(`/api/leagues/${encodeURIComponent(leagueCode)}/standings/form`, signal)
/** A team's results and fixtures in one competition. */
export const getTeam = (leagueCode: string, teamId: string, signal?: AbortSignal) =>
  getJson<TeamProfile>(`/api/leagues/${encodeURIComponent(leagueCode)}/teams/${encodeURIComponent(teamId)}`, signal)
/** A competition's matches still to be played, this month and next. */
export const getLeagueFixtures = (leagueCode: string, signal?: AbortSignal) =>
  getJson<LeagueFixtures>(`/api/leagues/${encodeURIComponent(leagueCode)}/fixtures`, signal)
/** A competition's whole season: results, matches in play and fixtures, in kickoff order. */
export const getLeagueSeason = (leagueCode: string, signal?: AbortSignal) =>
  getJson<LeagueFixtures>(`/api/leagues/${encodeURIComponent(leagueCode)}/season`, signal)
/** A competition's top scorers and top assisters for the current season. */
export const getLeagueLeaders = (leagueCode: string, signal?: AbortSignal) =>
  getJson<LeagueLeaders>(`/api/leagues/${encodeURIComponent(leagueCode)}/leaders`, signal)
/** Two further leaderboards of a competition. */
export const getLeaderBoards = (leagueCode: string, group: BoardGroup, signal?: AbortSignal) =>
  getJson<LeaderBoards>(`/api/leagues/${encodeURIComponent(leagueCode)}/leaders/${group}`, signal)
/** Teams of the followed leagues whose name contains the query (at least two characters). */
export const searchTeams = (query: string, signal?: AbortSignal) =>
  getJson<TeamSearchResult[]>(`/api/teams/search?q=${encodeURIComponent(query)}`, signal)
/** A player's season in one competition with the minutes it took, and the latest matches. */
export const getPlayerForm = (leagueCode: string, playerId: string, signal?: AbortSignal) =>
  getJson<PlayerForm>(`/api/leagues/${encodeURIComponent(leagueCode)}/players/${encodeURIComponent(playerId)}/form`, signal)
/** A player: who they are and their season in every competition. The league is the one they were found in. */
export const getPlayer = (leagueCode: string, playerId: string, signal?: AbortSignal) =>
  getJson<PlayerProfile>(`/api/leagues/${encodeURIComponent(leagueCode)}/players/${encodeURIComponent(playerId)}`, signal)
