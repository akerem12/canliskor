import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { useAccountData } from '../account/useAccountData'
import type { Match, MatchUpdatedMessage } from '../api/types'
import { readDevice, writeDevice } from '../deviceStorage'
import type { FavoritePlayer } from '../favorites/followedPlayers'
import type { Dictionary } from '../i18n/en'
import { routeToSearch } from '../route'
import { useStored } from '../useStored'
import { HideScoresKey, useHideScores } from '../spoilers'
import { accountWishes, AlertsStorageKey, describeUpdate, isFavoriteMatch, isMatchMuted, isMatchWatched, noAlerts, parseAlertSettings, pushWishes, toggleMatch, wantsAlert, withoutScore } from './alerts'
import { remember } from './history'
import { isQuietNow, QuietHoursKey, quietHoursOf } from './quietHours'
import { isNativeApp, onAppActiveChange } from '../native/app'
import { nativePermission, requestNativePermission, startNativeNotifications } from '../native/notifications'
import { pushSupported, syncPush } from './push'

/** "unsupported": this browser has no notifications at all. Otherwise the browser's own permission state. */
export type AlertPermission = 'unsupported' | NotificationPermission

export interface AlertsContextValue {
  permission: AlertPermission
  /**
   * Asks the browser (or the phone) for permission to notify, if the visitor hasn't decided yet, and gives back how that
   * stands now. Called when a team or a player is starred, since that switches its alerts on; it must run straight from
   * the click, or Safari won't ask.
   */
  askPermission: () => Promise<AlertPermission>
  /** True if this match will notify: a favourite team plays (and it isn't muted), or it was picked with the bell. */
  isAlertOn: (match: Match) => boolean
  /** True if a favourite team plays: the bell then mutes the match instead of picking it. */
  isFavoriteMatch: (match: Match) => boolean
  /** True if this favourite team's match was muted with the bell. */
  isMuted: (match: Match) => boolean
  /** Starts or stops alerts for one match; starting asks for permission first if needed. Gives back how that stands now. */
  toggleMatch: (match: Match) => Promise<AlertPermission>
}

/** How often an open page repeats what it wants to the server, in case the server lost it. */
const PushResyncMs = 10 * 60 * 1000

export const AlertsContext = createContext<AlertsContextValue | null>(null)

/** What the visitor has switched alerts on for, and the actions to change it. See useAlertsController. */
export function useAlerts(): AlertsContextValue {
  const value = useContext(AlertsContext)
  if (!value) throw new Error('useAlerts must be used inside <AlertsContext.Provider>')
  return value
}

/** Notifications exist here: always in the Android app, in a browser if it has the Notification API. */
const supported = () => isNativeApp || (typeof window !== 'undefined' && 'Notification' in window)

/** What the browser says right now. In the app the answer has to be asked for, so it starts as "not asked yet". */
const knownPermission = (): AlertPermission => (isNativeApp ? 'default' : supported() ? Notification.permission : 'unsupported')

/** As stored on this device, without the matches that are over by now. */
const settingsFrom = (stored: string | null) => parseAlertSettings(stored, Date.now())

/**
 * Match alerts, for every match of a favourite team, for single matches the visitor picked with the bell and for what
 * the players they follow do (kept in the account, or on this device without one). Favouriting a team or a player is all
 * it takes; there is nothing else to switch on.
 *
 * The server sends them all as push notifications, which arrive also while the site or the app is closed: the
 * reminder half an hour before kick-off, the line-ups, the kick-off, goals, missed penalties, red cards, half time
 * and full time. For
 * that it is told what this browser or phone follows (see push.ts). A browser without push (one that can only
 * show notifications from an open page) gets goals, kick-off, half time and full time from the live updates this
 * page receives instead, while it is open; nothing about players, as those updates don't say who did what.
 *
 * @param favoriteTeamIds Ids of the favourite teams. Favourite leagues don't alert.
 * @param players The players that are followed, with what is wanted of each.
 * @param onOpenMatch Called when a notification is clicked.
 * @param dictionary The words of the current language, for the notifications' text.
 * @param language The current language's code; the server writes the push notifications in it.
 * @returns The context value for the pages, `handleUpdate` to feed every live update into, and whether there are only
 * notifications as long as the page is open.
 */
export function useAlertsController(
  favoriteTeamIds: ReadonlySet<string>, players: readonly FavoritePlayer[], onOpenMatch: (match: Match) => void, dictionary: Dictionary, language: string,
) {
  const { mode, settled, owner, data, change } = useAccountData()
  const stored = useStored(AlertsStorageKey)
  const onDevice = useMemo(() => settingsFrom(stored), [stored])
  const settings = mode === 'guest' ? onDevice : data?.alerts ?? noAlerts
  const [permission, setPermission] = useState<AlertPermission>(knownPermission)
  // The app has to ask Android first. Until it answers, "nothing wanted" would end the phone's subscription at every
  // start, only to make a new one a moment later.
  const [permissionKnown, setPermissionKnown] = useState(!isNativeApp)

  // handleUpdate is called from the long-lived connection, so it reads the current values through refs.
  const settingsRef = useRef(settings)
  const favoritesRef = useRef(favoriteTeamIds)
  const openRef = useRef(onOpenMatch)
  const dictionaryRef = useRef(dictionary)
  const permissionRef = useRef(permission)
  useEffect(() => {
    permissionRef.current = permission
    settingsRef.current = settings
    favoritesRef.current = favoriteTeamIds
    openRef.current = onOpenMatch
    dictionaryRef.current = dictionary
  })

  // The app: listen for taps on notifications from the start, and ask Android what is allowed, again whenever
  // the app comes back to the front (the answer may have been changed in the phone's settings meanwhile).
  const channelName = dictionary.alerts.channelName
  useEffect(() => {
    if (!isNativeApp) return
    startNativeNotifications(channelName)
    const ask = () => void nativePermission().then(answer => {
      setPermission(answer)
      setPermissionKnown(true)
    }, () => {})
    ask()
    return onAppActiveChange(active => {
      if (active) ask()
    })
  }, [channelName])

  const switchMatch = useCallback((match: Match) => {
    if (mode === 'guest') {
      // What is stored now is changed, not what this tab showed: another tab may have been faster.
      const current = settingsFrom(readDevice(AlertsStorageKey))
      writeDevice(AlertsStorageKey, JSON.stringify(toggleMatch(current, match, favoritesRef.current)))
      return
    }
    const next = toggleMatch(settingsRef.current, match, favoritesRef.current)
    change({
      kind: 'match',
      match: { id: match.id, leagueCode: match.leagueCode, kickoff: match.kickoff },
      preference: isMatchMuted(next, match.id) ? 'mute' : isMatchWatched(next, match.id) ? 'watch' : null,
    })
  }, [mode, change])

  /** Whether notifications may be shown, asking the visitor if they haven't decided yet. */
  const ensurePermission = useCallback(async (): Promise<AlertPermission> => {
    if (!supported()) return 'unsupported'
    let result: NotificationPermission
    if (isNativeApp) {
      const current = await nativePermission()
      result = current === 'default' ? await requestNativePermission() : current
    } else {
      result = Notification.permission === 'default' ? await Notification.requestPermission() : Notification.permission
    }
    setPermission(result)
    return result
  }, [])

  const toggle = useCallback(async (match: Match) => {
    const starting = !wantsAlert(match, settingsRef.current, favoritesRef.current) || permissionRef.current !== 'granted'
    if (starting) {
      const allowed = await ensurePermission()
      if (allowed !== 'granted') return allowed
    }
    // Alerts that were only off for want of permission are on now: nothing to switch.
    if (!starting || !wantsAlert(match, settingsRef.current, favoritesRef.current)) switchMatch(match)
    return 'granted'
  }, [ensurePermission, switchMatch])

  // What the server should push, as text: the effect below only runs when the wishes themselves change.
  const { isOn: hideScores } = useHideScores()
  const quietHours = useStored(QuietHoursKey)
  const wishes = useMemo(
    () => {
      const device = { quietHours: quietHoursOf(quietHours), hideScores }
      return JSON.stringify(permission !== 'granted' ? null
        : mode === 'guest' ? pushWishes(settings, favoriteTeamIds, players, language, device)
        : accountWishes(language, device))
    },
    [permission, mode, settings, favoriteTeamIds, players, language, quietHours, hideScores],
  )
  useEffect(() => {
    // As long as it isn't certain who is here, nobody's notifications are touched.
    if (!permissionKnown || !settled) return
    const sync = () => void syncPush(JSON.parse(wishes), owner)
    const whenShown = () => {
      if (document.visibilityState === 'visible') sync()
    }

    sync()
    const timer = window.setInterval(sync, PushResyncMs)
    document.addEventListener('visibilitychange', whenShown)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', whenShown)
    }
  }, [wishes, permissionKnown, settled, owner])

  const handleUpdate = useCallback((message: MatchUpdatedMessage, previous: Match | undefined) => {
    // Where push works the server sends all of it, also while the page is open; this would say it twice.
    if (permissionRef.current !== 'granted' || pushSupported()) return
    if (!wantsAlert(message.match, settingsRef.current, favoritesRef.current) || isQuietNow()) return

    const update = describeUpdate(previous, message, dictionaryRef.current)
    if (!update) return
    const alert = readDevice(HideScoresKey) === 'on' ? withoutScore(update, message.match, dictionaryRef.current) : update

    try {
      const notification = new Notification(alert.title, { body: alert.body, tag: alert.tag, icon: '/favicon.svg' })
      notification.onclick = () => {
        window.focus()
        openRef.current(message.match)
        notification.close()
      }
      void remember({ key: alert.tag, title: alert.title, body: alert.body, url: `/${routeToSearch({ view: 'match', leagueCode: message.match.leagueCode, matchId: message.match.id }, '')}` })
    } catch {
      // Android Chrome and locked-down contexts forbid `new Notification()` directly; ignore gracefully.
    }
  }, [])

  const value = useMemo<AlertsContextValue>(() => ({
    permission,
    askPermission: ensurePermission,
    isAlertOn: match => permission === 'granted' && wantsAlert(match, settings, favoriteTeamIds),
    isFavoriteMatch: match => isFavoriteMatch(match, favoriteTeamIds),
    isMuted: match => isFavoriteMatch(match, favoriteTeamIds) && isMatchMuted(settings, match.id),
    toggleMatch: toggle,
  }), [permission, ensurePermission, settings, favoriteTeamIds, toggle])

  /** Without push, the notifications are this page's: it has to stay connected while nobody looks at it. */
  const needsOpenPage = useCallback(() => permissionRef.current === 'granted' && !pushSupported(), [])

  return { value, handleUpdate, needsOpenPage }
}
