import { useCallback, useState } from 'react'
import type { LeagueMatches, Match } from '../api/types'
import type { Favorites } from '../favorites/favorites'
import type { PickedMatch, SuggestedMatch } from './selection'
import { findMatch, nextSuggestion, refOf } from './selection'

/**
 * The match shown beside the list: the one the visitor chose, else a suggestion. It outlives the list, so coming back
 * from another page finds it as it was.
 * @param date The day the matches are of.
 * @param ready The day's matches are there.
 * @param enabled There is room for it; without, nothing is suggested.
 */
export function useQuickMatch(leagues: LeagueMatches[], date: string, ready: boolean, favorites: Favorites, enabled: boolean) {
  const [picked, setPicked] = useState<PickedMatch | null>(null)
  const [suggested, setSuggested] = useState<SuggestedMatch | null>(null)

  if (enabled && ready && picked === null) {
    const next = nextSuggestion(suggested, date, leagues, favorites)
    if (next !== suggested) setSuggested(next)
  }

  const pick = useCallback((match: Match, leagueName: string | undefined) => setPicked({ ...refOf(match), match, leagueName }), [])
  const current = picked ?? suggested
  const listed = current ? findMatch(leagues, current) : undefined

  return {
    selected: current,
    isPicked: picked !== null,
    match: listed ?? picked?.match,
    isListed: listed !== undefined,
    leagueName: (current && leagues.find(league => league.code === current.leagueCode)?.name) ?? picked?.leagueName,
    pick,
    /** The visitor turns to the match that was only suggested: from now on it is their choice. */
    engage: () => {
      if (picked === null && listed) pick(listed, leagues.find(league => league.code === listed.leagueCode)?.name)
    },
  }
}
