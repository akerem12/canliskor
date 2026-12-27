import { useState, useSyncExternalStore } from 'react'
import type { Match } from '../api/types'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import { isNativeApp } from '../native/app'
import { getPushState, onPushState, retryPush } from './push'
import type { AlertPermission } from './useAlerts'
import { useAlerts } from './useAlerts'

/** Why alerts can't be switched on, in words; null if they can. */
function blockedReason(permission: AlertPermission, t: Dictionary): string | null {
  if (permission === 'unsupported') return t.alerts.unsupported
  if (permission === 'denied') return isNativeApp ? t.alerts.deniedApp : t.alerts.denied
  return null
}

/** Notifications are allowed, but the server couldn't be told (or won't take) what to send here. Silent if all is well. */
export function PushProblemNotice() {
  const { t } = useI18n()
  const state = useSyncExternalStore(onPushState, getPushState, getPushState)
  const [isBusy, setIsBusy] = useState(false)
  if (state === 'fine') return null

  const retry = async () => {
    setIsBusy(true)
    await retryPush()
    setIsBusy(false)
  }
  return (
    <div className="alerts" role="status">
      <div className="alerts__row">
        <span className="alerts__text">{state === 'refused' ? t.alerts.refused : t.alerts.notRegistered}</span>
        <button className="cta cta--small" disabled={isBusy} onClick={() => void retry()}>{t.common.tryAgain}</button>
      </div>
    </div>
  )
}

/**
 * Favourite teams always alert, so there is nothing to switch. This only speaks up, on the Favourites page, when
 * notifications aren't allowed: why not, or a button to allow them (for teams starred before permission was asked).
 * Or when they are, but wouldn't arrive.
 */
export function TeamAlertsNotice({ teamCount }: { teamCount: number }) {
  const { t } = useI18n()
  const { permission, askPermission } = useAlerts()
  if (permission === 'granted') return <PushProblemNotice />
  if (teamCount === 0) return null

  const blocked = blockedReason(permission, t)
  return (
    <div className="alerts" role="status">
      <div className="alerts__row">
        <span className="alerts__text">{blocked ?? t.alerts.enableHint}</span>
        {!blocked && <button className="cta cta--small" onClick={() => void askPermission()}>{t.alerts.enable}</button>}
      </div>
    </div>
  )
}

/**
 * A bell for one match: filled while it notifies, an outline while not. A favourite team's match notifies by itself,
 * so there the bell starts filled and mutes this one match (the team stays a favourite); on another match it
 * switches alerts on for that match only. Shown on the match's page until it is over; what it does is in its
 * tooltip and label.
 */
export function MatchAlertButton({ match }: { match: Match }) {
  const { t } = useI18n()
  const { permission, isAlertOn, isFavoriteMatch, isMuted, toggleMatch } = useAlerts()
  if (match.status === 'Finished' || match.status === 'Cancelled' || match.status === 'Postponed') return null

  const blocked = blockedReason(permission, t)
  const watched = isAlertOn(match)
  const label = blocked
    ?? (watched ? (isFavoriteMatch(match) ? t.alerts.mute : t.alerts.stop)
      : isMuted(match) ? t.alerts.unmute
      : t.alerts.start)

  return (
    <button
      className={watched ? 'bell bell--on' : 'bell'}
      aria-pressed={watched}
      aria-label={label}
      disabled={blocked !== null}
      title={label}
      onClick={() => void toggleMatch(match)}
    >
      <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden>
        <path
          d="M12 3a6 6 0 0 0-6 6v3.6L4.3 15.4A1 1 0 0 0 5.2 17h13.6a1 1 0 0 0 .9-1.6L18 12.6V9a6 6 0 0 0-6-6Zm-2.2 16a2.3 2.3 0 0 0 4.4 0Z"
          fill={watched ? 'currentColor' : 'none'}
          stroke="currentColor"
          strokeWidth="1.8"
          strokeLinejoin="round"
        />
      </svg>
    </button>
  )
}
