import { useState, useSyncExternalStore } from 'react'
import type { Match } from '../api/types'
import { BellIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import { say } from '../notice'
import { blockedReason } from './blockedReason'
import { getPushState, onPushState, retryPush } from './push'
import { useAlerts } from './useAlerts'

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
 * Favourite teams and followed players alert by themselves. This only speaks up, on the Favourites page, when
 * notifications aren't allowed: why not, or a button to allow them (for those starred before permission was asked).
 * Or when they are, but wouldn't arrive.
 * @param count How many there are that something would be sent for.
 */
export function TeamAlertsNotice({ count }: { count: number }) {
  const { t } = useI18n()
  const { permission, askPermission } = useAlerts()
  if (permission === 'granted') return <PushProblemNotice />
  if (count === 0) return null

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
