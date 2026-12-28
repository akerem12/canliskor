import { useId } from 'react'
import { blockedReason } from '../alerts/blockedReason'
import { useAlerts } from '../alerts/useAlerts'
import { BellIcon, CheckIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import { say } from '../notice'
import type { FavoritePlayer } from './followedPlayers'
import { alertGroups, isSilent, ratingAlerts, toggleAlert, toggleSilence } from './followedPlayers'
import { useFavorites } from './useFavorites'

/** The bell of a followed player: crossed out, nothing about them is sent, and what was chosen stays for later. */
export function PlayerBell({ player }: { player: FavoritePlayer }) {
  const { t } = useI18n()
  const { choosePlayers } = useFavorites()
  const { askPermission } = useAlerts()
  const silent = isSilent(player)
  const label = silent ? t.favourites.players.unmute(player.name) : t.favourites.players.mute(player.name)

  return (
    <button
      className={silent ? 'iconbutton bell' : 'iconbutton bell bell--on'}
      aria-pressed={!silent}
      aria-label={label}
      title={label}
      onClick={async () => {
        choosePlayers([player.playerId], toggleSilence(player))
        if (!silent) return
        // The choice holds all the same: with an account it is for its other devices as well.
        const reason = blockedReason(await askPermission(), t)
        if (reason) say(reason)
      }}
    >
      <BellIcon size={19} filled={!silent} off={silent} />
    </button>
  )
}

/**
 * What to hear about one player, each on its own.
 * @param hasRatings False if matches get no ratings here: the two that need them can't be chosen then.
 * @param children What else can be done with this choice.
 */
export function PlayerAlertSettings({ player, hasRatings, children }: { player: FavoritePlayer; hasRatings: boolean | null; children?: React.ReactNode }) {
  const { t } = useI18n()
  const { choosePlayers } = useFavorites()
  const words = t.favourites.players
  const id = useId()

  return (
    <div className="player-alerts" role="group" aria-label={words.settingsOf(player.name)}>
      {(['lineup', 'match', 'after'] as const).map(group => (
        <div key={group} className="player-alerts__group" role="group" aria-labelledby={`${id}-${group}`}>
          <span className="player-alerts__title" id={`${id}-${group}`}>{words.groups[group]}</span>
          <div className="player-alerts__choices">
            {alertGroups[group].map(alert => {
              const on = player.alerts.includes(alert)
              return (
                <button
                  key={alert}
                  className={on ? 'chip chip--active' : 'chip'}
                  aria-pressed={on}
                  disabled={hasRatings === false && ratingAlerts.has(alert)}
                  onClick={() => choosePlayers([player.playerId], { alerts: toggleAlert(player.alerts, alert) })}
                >
                  {on && <CheckIcon size={13} />}
                  {words.alerts[alert]}
                </button>
              )
            })}
          </div>
          {group === 'after' && hasRatings === false && <p className="player-alerts__note">{words.noRatings}</p>}
        </div>
      ))}
      {children}
    </div>
  )
}
