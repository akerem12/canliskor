import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { describeError, getMatchDetail, isAbortError } from '../api/http'
import type { Match, MatchDetail } from '../api/types'
import { localizeNames } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import { newerRatings } from '../ratings'
import type { WatchMatch } from './useLiveScores'

/**
 * The newer of two details of the same match: a REST response and a push can arrive in either order. The ratings have
 * a time of their own, as they also change when nothing else does.
 */
export function newerDetail(current: MatchDetail | null, incoming: MatchDetail): MatchDetail {
  if (!current) return incoming

  const [newer, older] = Date.parse(current.lastUpdatedUtc) > Date.parse(incoming.lastUpdatedUtc) ? [current, incoming] : [incoming, current]
  const ratings = newerRatings(newer.ratings, older.ratings)
  return ratings !== newer.ratings ? { ...newer, ratings } : newer
}

/** Of a match that is over nothing may be pushed, so a page opened before the players' statistics were there asks again. */
const AskAgainAfter = 8_000
const MostAsked = 15

interface DetailState {
  key: string
  detail: MatchDetail | null
  error: string | null
}

/**
 * One match's line-ups, events and statistics. Loaded over REST, then kept current by the server: while the match
 * is in play and this page is open, every poll pushes a fresh detail (cards and substitutions included).
 * Also reloads at once when the pushed match changes score or status, which covers kickoff and full time, and
 * regularly as long as there is no live connection.
 * @param pushed The match as kept current over SignalR, if it is on the day being shown.
 */
export function useMatchDetail(leagueCode: string, matchId: string, pushed: Match | undefined, watchMatch: WatchMatch) {
  const { language, t } = useI18n()
  const matchKey = `${leagueCode}/${matchId}`
  const [state, setState] = useState<DetailState>({ key: matchKey, detail: null, error: null })
  const [attempt, setAttempt] = useState(0)

  const tRef = useRef(t)
  useEffect(() => {
    tRef.current = t
  }, [t])

  // Track changes in pushed score/status without triggering a duplicate fetch when pushed first arrives on connect.
  const changeKey = pushed ? `${pushed.status}|${pushed.score?.home}-${pushed.score?.away}` : ''
  const [refreshTick, setRefreshTick] = useState(0)
  const lastChangeRef = useRef<{ key: string; changeKey: string }>({ key: matchKey, changeKey })
  useEffect(() => {
    const prev = lastChangeRef.current
    if (prev.key !== matchKey) {
      lastChangeRef.current = { key: matchKey, changeKey }
      return
    }
    if (prev.changeKey && changeKey && prev.changeKey !== changeKey) {
      setRefreshTick(n => n + 1)
    }
    lastChangeRef.current = { key: matchKey, changeKey }
  }, [matchKey, changeKey])

  useEffect(() => {
    const controller = new AbortController()
    getMatchDetail(leagueCode, matchId, controller.signal).then(
      d => {
        if (controller.signal.aborted) return
        setState(current => ({
          key: matchKey,
          detail: newerDetail(current.key === matchKey ? current.detail : null, d),
          error: null,
        }))
      },
      (e: unknown) => {
        if (!controller.signal.aborted && !isAbortError(e)) {
          setState(current => ({
            key: matchKey,
            detail: current.key === matchKey ? current.detail : null,
            error: describeError(e, tRef.current),
          }))
        }
      },
    )
    return () => {
      controller.abort()
    }
  }, [leagueCode, matchId, matchKey, refreshTick, attempt])

  useEffect(
    () => watchMatch(leagueCode, matchId, {
      onDetail: d => {
        setState(current => ({
          key: matchKey,
          detail: newerDetail(current.key === matchKey ? current.detail : null, d),
          error: null,
        }))
      },
      // The live connection was gone, or still is: nothing was pushed meanwhile.
      onMissed: () => setRefreshTick(n => n + 1),
    }),
    [leagueCode, matchId, matchKey, watchMatch],
  )

  const detail = state.key === matchKey ? state.detail : null
  const isWaiting = detail?.noRatings === 'Loading' && detail.match.status === 'Finished'
  const askedRef = useRef({ key: matchKey, times: 0 })
  useEffect(() => {
    if (askedRef.current.key !== matchKey) askedRef.current = { key: matchKey, times: 0 }
    if (!isWaiting || askedRef.current.times >= MostAsked) return
    const timer = setTimeout(() => {
      askedRef.current.times++
      setRefreshTick(n => n + 1)
    }, AskAgainAfter)
    return () => clearTimeout(timer)
  }, [matchKey, isWaiting, detail])

  const retry = useCallback(() => {
    setState({ key: matchKey, detail: null, error: null })
    setAttempt(n => n + 1)
  }, [matchKey])

  const current = state.key === matchKey ? state : { detail: null, error: null }
  const localized = useMemo(() => localizeNames(current.detail, language), [current.detail, language])

  return { detail: localized, error: current.error, retry }
}
