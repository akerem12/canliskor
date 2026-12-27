import { useState, useSyncExternalStore } from 'react'
import type { Match } from '../api/types'
import { BellIcon } from '../components/Icons'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import { isNativeApp } from '../native/app'
import { say } from '../notice'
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
        <button className="button button--primary" disabled={isBusy} onClick={() => void retry()}>{t.common.tryAgain}</button>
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
        {!blocked && <button className="button button--primary" onClick={() => void askPermission()}>{t.alerts.enable}</button>}
      </div>
    </div>
  )
}

/**
 * A bell for one match: filled while it notifies, an outline while not. A favourite team's match notifies by itself,
 * so there the bell starts filled and mutes this one match (the team stays a favourite), which crosses it out; on another
 * match it switches alerts on for that match only. Not there once the match is over. Where notifications aren't
 * allowed a press says why, as nothing else on a phone would.
 */
export function MatchAlertButton({ match }: { match: Match }) {
  const { t } = useI18n()
  const { permission, isAlertOn, isFavoriteMatch, isMuted, toggleMatch } = useAlerts()
  if (match.status === 'Finished' || match.status === 'Cancelled' || match.status === 'Postponed') return null

  const blocked = blockedReason(permission, t)
  const watched = isAlertOn(match)
  const muted = isMuted(match)
  const action = watched ? (isFavoriteMatch(match) ? t.alerts.mute : t.alerts.stop)
    : muted ? t.alerts.unmute
    : t.alerts.start

  return (
    <button
      className={watched ? 'iconbutton bell bell--on' : 'iconbutton bell'}
      aria-pressed={watched}
      aria-label={`${t.match.versus(match.homeTeam.shortName, match.awayTeam.shortName)}: ${blocked ?? action}`}
      title={blocked ?? action}
      onClick={async () => {
        // It may have been refused just now.
        const reason = blocked ?? blockedReason(await toggleMatch(match), t)
        if (reason) say(reason)
      }}
    >
      <BellIcon size={19} filled={watched} off={muted} />
    </button>
  )
}
