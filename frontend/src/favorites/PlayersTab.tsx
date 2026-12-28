import { useId, useState } from 'react'
import { useAlerts } from '../alerts/useAlerts'
import { pushSupported } from '../alerts/push'
import type { PlayerSummary } from '../api/types'
import { EmptyState, PlayerAvatar, TeamLogo } from '../components/common'
import { ChevronDownIcon, UsersIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import { say } from '../notice'
import { usePlayerProfile } from '../players/usePlayerProfile'
import { FavoriteButton } from './FavoriteButton'
import type { FavoritePlayer } from './followedPlayers'
import { allAlerts, sameAlerts } from './followedPlayers'
import { PlayerAlertSettings, PlayerBell } from './PlayerAlertSettings'
import { useFavorites } from './useFavorites'
import { usePlayerDetails } from './usePlayerDetails'

/** The players the visitor follows: who they play for now, and what to hear about each. */
export function FollowedPlayers({ onSearch }: { onSearch: () => void }) {
  const { t } = useI18n()
  const { favorites: { players } } = useFavorites()
  const { permission } = useAlerts()
  const details = usePlayerDetails(players)
  const [openId, setOpenId] = useState<string | null>(null)
  const words = t.favourites.players

  if (players.length === 0) {
    return (
      <div className="panel">
        <EmptyState icon={<UsersIcon size={28} />} title={words.emptyTitle} hint={words.emptyHint} />
        <div className="panel__actions">
          <button className="button button--primary" onClick={onSearch}>{t.favourites.search}</button>
        </div>
      </div>
    )
  }

  return (
    <section className="panel" aria-labelledby="followed-players">
      <h3 className="panel__title" id="followed-players">{words.title}</h3>
      {permission === 'granted' && !pushSupported() && <p className="notice" role="status">{words.noPush}</p>}
      {details.failed && (
        <p className="notice" role="status">
          {words.clubsFailed} <button className="notice__retry" onClick={details.retry}>{t.common.tryAgain}</button>
        </p>
      )}
      <ul className="followed">
        {players.map(player => (
          <Followed
            key={player.playerId}
            player={player}
            details={details.of(player.playerId)}
            hasRatings={details.hasRatings}
            isOpen={openId === player.playerId}
            onToggle={() => setOpenId(id => (id === player.playerId ? null : player.playerId))}
          />
        ))}
      </ul>
      <p className="panel__note">{words.note}</p>
    </section>
  )
}

function Followed({ player, details, hasRatings, isOpen, onToggle }: {
  player: FavoritePlayer
  details: PlayerSummary | undefined
  hasRatings: boolean | null
  isOpen: boolean
  onToggle: () => void
}) {
  const { t } = useI18n()
  const { favorites, choosePlayers } = useFavorites()
  const openPlayer = usePlayerProfile()
  const settingsId = useId()
  const words = t.favourites.players
  const name = details?.name ?? player.name
  // Once it is known who they play for, "nobody" is an answer too.
  const team = details ? details.team : player.team
  const facts = [details?.position && t.positions[details.position], details?.jersey && `#${details.jersey}`].filter(Boolean).join(' · ')
  const others = favorites.players.filter(other => !sameAlerts(other.alerts, player.alerts)).map(other => other.playerId)

  return (
    <li className="followed__item">
      <div className="followed__row">
        <button className="followed__who" title={words.openProfile(name)} onClick={() => openPlayer({ leagueCode: player.leagueCode, playerId: player.playerId, name })}>
          <PlayerAvatar photoUrl={null} name={name} size={40} />
          <span className="followed__text">
            <strong>{name}</strong>
            <span className="followed__club">
              {team && <TeamLogo team={team} size={16} />}
              <span className="followed__team">{team?.name ?? words.noClub}</span>
            </span>
            {facts && <span className="followed__facts">{facts}</span>}
          </span>
        </button>
        <PlayerBell player={{ ...player, name }} />
        <FavoriteButton player={{ ...player, name }} size="large" />
      </div>
      <button className="followed__more" aria-expanded={isOpen} aria-controls={settingsId} onClick={onToggle}>
        <span>{words.settings}: {player.muted ? words.muted : words.chosen(player.alerts.length, allAlerts.length)}</span>
        <ChevronDownIcon size={15} className={isOpen ? 'followed__chevron followed__chevron--open' : 'followed__chevron'} />
      </button>
      <div id={settingsId} hidden={!isOpen}>
        {isOpen && (
          <PlayerAlertSettings player={{ ...player, name }} hasRatings={hasRatings}>
            {others.length > 0 && (
              <button
                className="button"
                onClick={() => {
                  choosePlayers(others, { alerts: player.alerts })
                  say(words.forAllDone)
                }}
              >
                {words.forAll}
              </button>
            )}
          </PlayerAlertSettings>
        )}
      </div>
    </li>
  )
}
