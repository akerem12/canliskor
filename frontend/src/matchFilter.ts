import type { LeagueMatches, Match } from './api/types'
import { isInPlay } from './api/types'

export const matchFilters = ['all', 'live', 'upcoming', 'finished'] as const
/** Which matches of the day the list shows. A postponed or cancelled one is only among all of them. */
export type MatchFilter = (typeof matchFilters)[number]

const passes: Record<MatchFilter, (match: Match) => boolean> = {
  all: () => true,
  live: match => isInPlay(match.status),
  upcoming: match => match.status === 'Scheduled',
  finished: match => match.status === 'Finished',
}

/** The leagues with only the matches that pass, without those that have none. A league that keeps all of them stays the same object. */
export function filterLeagues(leagues: LeagueMatches[], filter: MatchFilter): LeagueMatches[] {
  if (filter === 'all') return leagues
  return leagues.flatMap(league => {
    const matches = league.matches.filter(passes[filter])
    if (matches.length === 0) return []
    return matches.length === league.matches.length ? [league] : [{ ...league, matches }]
  })
}

export const countLive = (leagues: LeagueMatches[]) =>
  leagues.reduce((count, league) => count + league.matches.filter(passes.live).length, 0)
