import type { DayCompleteness, LeagueMatches, Match, MatchUpdatedMessage } from '../api/types'

// Pure state logic for the live scoreboard, kept free of React and SignalR so it can be unit-tested.

/** One day's matches as the server had them. */
export interface LoadedDay {
  leagues: LeagueMatches[]
  completeness: DayCompleteness
  missingLeagues: string[]
}

export interface ScoresState extends LoadedDay {
  /** False until the chosen day is there; what is in the list until then is the day before the change. */
  loaded: boolean
  /** How many requests for the chosen day are under way. */
  requests: number
  /**
   * Updates received while something was being loaded. The REST response may have been read from the store just before
   * an update was stored, so these are replayed, in arrival order, on top of the loaded data.
   */
  pending: MatchUpdatedMessage[]
}

export type ScoresAction =
  /** Another day was chosen; `known` is what it looked like when it was last shown. */
  | { type: 'loading'; known?: LoadedDay }
  /** The day on the screen is asked for again, behind the scenes. */
  | { type: 'refreshing' }
  | ({ type: 'loaded' } & LoadedDay)
  /** A request came to nothing, or its answer isn't wanted any more. */
  | { type: 'dropped' }
  | { type: 'update'; message: MatchUpdatedMessage }

const nothing: LoadedDay = { leagues: [], completeness: 'Loading', missingLeagues: [] }

export const initialState: ScoresState = { ...nothing, loaded: false, requests: 0, pending: [] }

export function scoresReducer(state: ScoresState, action: ScoresAction): ScoresState {
  switch (action.type) {
    case 'loading':
      // Keep showing the old data while loading.
      return { ...state, ...action.known, loaded: action.known !== undefined, requests: state.requests + 1 }
    case 'refreshing':
      return { ...state, requests: state.requests + 1 }
    case 'loaded':
      return finished({
        ...state,
        leagues: reuse(state.leagues, state.pending.reduce(applyUpdate, action.leagues)),
        completeness: action.completeness,
        missingLeagues: action.missingLeagues.join() === state.missingLeagues.join() ? state.missingLeagues : action.missingLeagues,
        loaded: true,
      })
    case 'dropped':
      return finished(state)
    case 'update':
      return {
        ...state,
        leagues: applyUpdate(state.leagues, action.message),
        pending: state.requests > 0 ? [...state.pending, action.message] : state.pending,
      }
  }
}

/** Whether anything that is on the screen is different. */
export const looksDifferent = (before: ScoresState, after: ScoresState) =>
  before.leagues !== after.leagues || before.loaded !== after.loaded
  || before.completeness !== after.completeness || before.missingLeagues !== after.missingLeagues

/** The updates are kept as long as an answer may come that doesn't have them yet. */
function finished(state: ScoresState): ScoresState {
  const requests = Math.max(0, state.requests - 1)
  return { ...state, requests, pending: requests === 0 ? [] : state.pending }
}

/**
 * The new list, made of the old one's objects wherever they say the same: most of a day is as it was a moment ago, and
 * what is the same object needn't be drawn again.
 */
export function reuse(before: LeagueMatches[], after: LeagueMatches[]): LeagueMatches[] {
  const known = new Map(before.map(league => [league.code, league]))
  const leagues = after.map(league => {
    const old = known.get(league.code)
    if (!old) return league
    const oldMatches = new Map(old.matches.map(match => [match.id, match]))
    const matches = league.matches.map(match => {
      const oldMatch = oldMatches.get(match.id)
      return oldMatch && JSON.stringify(oldMatch) === JSON.stringify(match) ? oldMatch : match
    })
    const isSame = matches.length === old.matches.length && matches.every((match, i) => match === old.matches[i])
      && league.name === old.name && league.lastUpdatedUtc === old.lastUpdatedUtc
    return isSame ? old : { ...league, matches }
  })
  return leagues.length === before.length && leagues.every((league, i) => league === before[i]) ? before : leagues
}

/** Goals scored so far by both teams; none before kick-off or for a match not seen before. */
export const goalsIn = (match: Match | undefined) => (match?.score ? match.score.home + match.score.away : 0)

/** Replaces the match with the same id. Unknown matches are ignored (same rule as the backend's change detector). */
export function applyUpdate(leagues: LeagueMatches[], { match }: MatchUpdatedMessage): LeagueMatches[] {
  const isIt = (league: LeagueMatches) => league.code === match.leagueCode && league.matches.some(m => m.id === match.id)
  if (!leagues.some(isIt)) return leagues
  return leagues.map(league => (isIt(league) ? { ...league, matches: league.matches.map(m => (m.id === match.id ? match : m)) } : league))
}

/**
 * Today's matches plus matches from /live that aren't in today's list — i.e. yesterday's games still running
 * past midnight. Leagues follow the configured order; matches are sorted by kickoff.
 */
export function mergeLeagues(today: LeagueMatches[], live: LeagueMatches[], order: string[]): LeagueMatches[] {
  const byCode = new Map(today.map(l => [l.code, l]))

  for (const league of live) {
    const existing = byCode.get(league.code)
    if (!existing) {
      byCode.set(league.code, league)
      continue
    }
    const known = new Set(existing.matches.map(m => m.id))
    const extra = league.matches.filter(m => !known.has(m.id))
    if (extra.length > 0) {
      byCode.set(league.code, { ...existing, matches: [...existing.matches, ...extra] })
    }
  }

  const rank = (code: string) => (order.includes(code) ? order.indexOf(code) : order.length)
  return [...byCode.values()]
    .sort((a, b) => rank(a.code) - rank(b.code))
    .map(l => ({ ...l, matches: [...l.matches].sort((a, b) => Date.parse(a.kickoff) - Date.parse(b.kickoff)) }))
}
