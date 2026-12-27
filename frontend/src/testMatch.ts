import type { LeagueMatches, Match, MatchStatus, Team } from './api/types'

export const team = (id: string, name: string, overrides: Partial<Team> = {}): Team => ({ id, name, shortName: name, logoUrl: null, ...overrides })

/** For tests: a match, with a score as soon as it has kicked off. */
export function match(id: string, status: MatchStatus = 'Scheduled', overrides: Partial<Match> = {}): Match {
  const hasStarted = status === 'Live' || status === 'HalfTime' || status === 'Finished'
  return {
    id, leagueCode: 'tur.1', kickoff: '2026-12-26T19:00:00+03:00', status, clock: status === 'Live' ? "67'" : null,
    homeTeam: team(`${id}h`, 'Galatasaray'), awayTeam: team(`${id}a`, 'Fenerbahçe'),
    score: hasStarted ? { home: 2, away: 1 } : null, venue: null, odds: null, ...overrides,
  }
}

export const league = (code: string, ...matches: Match[]): LeagueMatches =>
  ({ code, name: code, lastUpdatedUtc: '2026-12-26T16:00:00Z', matches: matches.map(m => ({ ...m, leagueCode: code })) })
