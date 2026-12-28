// Hidden scores: for somebody who watches a match later and doesn't want to know how it ended. Chosen for this device;
// one match can be uncovered on its page, which holds until the page is closed.

import { createContext, useCallback, useContext, useMemo, useState } from 'react'
import type { Match, Score } from './api/types'
import { writeDevice } from './deviceStorage'
import { useStored } from './useStored'

export const HideScoresKey = 'canliskor.hideScores.v1'

/** Nobody still means to watch a match after this long, and a season's results without scores would be of no use. */
const HiddenForMs = 7 * 24 * 60 * 60_000

/** Anything that tells how a match stands or ended: a match, or an earlier meeting of two teams. */
type Scored = Pick<Match, 'id' | 'kickoff'> & { score: Score | null }

export const isRecentScore = ({ kickoff, score }: Scored, now: number) =>
  score !== null && now - Date.parse(kickoff) < HiddenForMs

/** Whether scores are hidden on this device, and the switch for it. */
export function useHideScores() {
  const isOn = useStored(HideScoresKey) === 'on'
  return { isOn, toggle: () => writeDevice(HideScoresKey, isOn ? null : 'on') }
}

export interface Spoilers {
  /** True if this score mustn't be shown. */
  isHidden: (scored: Scored) => boolean
  /** The visitor wants to know this one. */
  reveal: (matchId: string) => void
}

/** Without a provider every score is shown. */
export const SpoilersContext = createContext<Spoilers>({ isHidden: () => false, reveal: () => {} })

export const useSpoilers = () => useContext(SpoilersContext)

/** The one of the page; see SpoilersContext. */
export function useSpoilersController(): Spoilers {
  const { isOn } = useHideScores()
  const [revealed, setRevealed] = useState<ReadonlySet<string>>(new Set())
  const reveal = useCallback((matchId: string) => setRevealed(before => new Set(before).add(matchId)), [])
  return useMemo(
    () => ({ isHidden: scored => isOn && !revealed.has(scored.id) && isRecentScore(scored, Date.now()), reveal }),
    [isOn, revealed, reveal],
  )
}
