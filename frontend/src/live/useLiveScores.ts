import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { apiUrl } from '../api/base'
import { describeError, getLeagues, getLive } from '../api/http'
import type { Match, MatchUpdatedMessage } from '../api/types'
import { MaxDaysAway } from '../components/DateNav'
import { localizeNames } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import { onAppActiveChange } from '../native/app'
import { addDays, istanbulToday } from '../time'
import { getDayOnce } from './firstDay'
import { announceAccountChange, setLiveConnection } from './liveConnection'
import type { ConnectionStatus, WatchedMatch } from './liveSession'
import { LiveSession } from './liveSession'
import { goalsIn, initialState } from './matchState'

const HubUrl = apiUrl('/hubs/live-scores')
const GoalHighlightMs = 10_000

/** SignalR is fetched when it is needed: the matches are on the screen before it is. */
async function connect() {
  const { HubConnectionBuilder, LogLevel } = await import('@microsoft/signalr')
  return new HubConnectionBuilder()
    // No cookies to other sites: the app calls the server from an address of its own, and scores need none.
    .withUrl(HubUrl, { withCredentials: false })
    .configureLogging(LogLevel.Error)
    .build()
}

/**
 * Tells the server a match page is open, so it pushes that match's detail while it is in play.
 * @returns A function that stops watching.
 */
export type WatchMatch = (leagueCode: string, matchId: string, on: Pick<WatchedMatch, 'onDetail' | 'onMissed'>) => () => void

/** Called for every pushed update, with the match as it was known before it (if it was). */
export type UpdateListener = (message: MatchUpdatedMessage, previous: Match | undefined) => void

/**
 * One day's matches, kept current; see {@link LiveSession} for how.
 * @param dayOffset Days from today (Istanbul): 0 = today, -1 = yesterday. Relative on purpose, so "today" moves on at midnight.
 * @param onUpdate Told about every pushed update, whichever day is shown (match alerts hang off this).
 * @param isNeededHidden True if alerts come from this page itself: then it stays connected while nobody looks at it.
 */
export function useLiveScores(dayOffset: number, onUpdate: UpdateListener, isNeededHidden: () => boolean) {
  const [state, setState] = useState(initialState)
  const [status, setStatus] = useState<ConnectionStatus>('connecting')
  const [date, setDate] = useState(() => addDays(istanbulToday(), dayOffset))
  const [recentGoals, setRecentGoals] = useState<ReadonlySet<string>>(new Set())
  const [failure, setFailure] = useState<unknown>(null)
  const { language, t } = useI18n()

  // The session lives as long as the page, so it reads what changes through refs.
  const sessionRef = useRef<LiveSession | null>(null)
  const watchedRef = useRef<WatchedMatch | null>(null)
  const firstOffset = useRef(dayOffset)
  const onUpdateRef = useRef(onUpdate)
  const isNeededHiddenRef = useRef(isNeededHidden)
  const languageRef = useRef(language)
  useEffect(() => {
    languageRef.current = language
    onUpdateRef.current = onUpdate
    isNeededHiddenRef.current = isNeededHidden
  }, [language, onUpdate, isNeededHidden])

  useEffect(() => {
    const goalTimers = new Map<string, ReturnType<typeof setTimeout>>()

    function highlightGoal(matchId: string) {
      clearTimeout(goalTimers.get(matchId))
      setRecentGoals(previous => new Set(previous).add(matchId))
      goalTimers.set(matchId, setTimeout(() => {
        goalTimers.delete(matchId)
        setRecentGoals(previous => {
          const next = new Set(previous)
          next.delete(matchId)
          return next
        })
      }, GoalHighlightMs))
    }

    const session = new LiveSession(
      { getDay: getDayOnce, getLive, getLeagues, connect },
      {
        scores: setState,
        status: setStatus,
        date: setDate,
        error: setFailure,
        connection: setLiveConnection,
        accountChanged: announceAccountChange,
        updated: (message, previous) => {
          if (message.scoreChanged && goalsIn(message.match) > goalsIn(previous)) highlightGoal(message.match.id)
          try {
            // Alerts name the teams, so they get the update in the site's language.
            onUpdateRef.current(localizeNames(message, languageRef.current), localizeNames(previous, languageRef.current))
          } catch {
            // Notification errors (e.g. revoked permission) must never disrupt live updates.
          }
        },
      },
      { offset: firstOffset.current, maxDaysAway: MaxDaysAway, isNeededHidden: () => isNeededHiddenRef.current() },
    )
    sessionRef.current = session
    if (watchedRef.current) session.watch(watchedRef.current)
    session.start()

    const onVisibility = () => session.setVisible(document.visibilityState === 'visible')
    const onOnline = () => session.backOnline()
    document.addEventListener('visibilitychange', onVisibility)
    window.addEventListener('online', onOnline)
    const stopListening = onAppActiveChange(active => session.setActive(active))
    return () => {
      document.removeEventListener('visibilitychange', onVisibility)
      window.removeEventListener('online', onOnline)
      stopListening()
      sessionRef.current = null
      session.dispose()
      goalTimers.forEach(clearTimeout)
    }
  }, [])

  useEffect(() => {
    firstOffset.current = dayOffset
    sessionRef.current?.show(dayOffset)
  }, [dayOffset])

  const watchMatch = useCallback<WatchMatch>((leagueCode, matchId, on) => {
    const watched = { leagueCode, matchId, ...on }
    watchedRef.current = watched
    // On the first page the session isn't there yet (its effects run last); it is told when it starts.
    sessionRef.current?.watch(watched)
    return () => {
      if (watchedRef.current === watched) watchedRef.current = null
      sessionRef.current?.unwatch(watched)
    }
  }, [])

  /** Stops waiting for the current attempt to connect and tries again at once. */
  const retry = useCallback(() => sessionRef.current?.retry(), [])

  const leagues = useMemo(() => localizeNames(state.leagues, language), [state.leagues, language])

  return {
    leagues,
    loaded: state.loaded,
    completeness: state.completeness,
    missingLeagues: state.missingLeagues,
    status, date, recentGoals,
    error: failure === null ? null : describeError(failure, t),
    watchMatch, retry,
  }
}
