// Which match is shown beside the list (on a phone: over it).

import type { LeagueMatches, Match } from '../api/types'
import { isInPlay } from '../api/types'
import type { Favorites } from '../favorites/favorites'
import { pinFavorites } from '../favorites/pinned'

export interface MatchRef {
  leagueCode: string
  matchId: string
}

/** A match the visitor chose. It stays chosen until they choose another, also on a day it isn't played. */
export interface PickedMatch extends MatchRef {
  /** As it was when it was chosen, for as long as nothing newer is known. */
  match: Match
  leagueName: string | undefined
}

/** A match shown because none has been chosen yet. */
export interface SuggestedMatch extends MatchRef {
  /** The day it was suggested on. */
  date: string
}

export const refOf = (match: Match): MatchRef => ({ leagueCode: match.leagueCode, matchId: match.id })

export const findMatch = (leagues: LeagueMatches[], { leagueCode, matchId }: MatchRef): Match | undefined =>
  leagues.find(league => league.code === leagueCode)?.matches.find(match => match.id === matchId)

/**
 * What to show as long as nothing has been chosen: the first live match of a favourite, else the first live one of the
 * list, else nothing. One that is shown stays, whatever else kicks off, as long as the day has it.
 */
export function nextSuggestion(current: SuggestedMatch | null, date: string, leagues: LeagueMatches[], favorites: Favorites): SuggestedMatch | null {
  if (current?.date === date && findMatch(leagues, current)) return current
  const pinned = pinFavorites(leagues, favorites)
  const live = [...pinned.teamMatches, ...pinned.leagues.flatMap(league => league.matches)].find(match => isInPlay(match.status))
  return live ? { ...refOf(live), date } : null
}
