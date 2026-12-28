import { useContext } from 'react'
import { AlertsContext } from '../alerts/useAlerts'
import { StarIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import type { FavoriteLeague, FavoriteTeam } from './favorites'
import { favoritePlayer, isFavoriteLeague, isFavoriteTeam } from './favorites'
import type { PlayerToFollow } from './followedPlayers'
import { useFavorites } from './useFavorites'

type Props = ({ team: FavoriteTeam } | { league: FavoriteLeague } | { player: PlayerToFollow }) & {
  /** "large" on a page's header, "small" inside rows and lists. */
  size?: 'small' | 'large'
}

/**
 * A star that adds a team, a league or a player to the favourites, or takes it out again. A favourite team's matches
 * and what a player does are notified, so starring one also asks for permission to notify if that hasn't been decided yet.
 */
export function FavoriteButton(props: Props) {
  const { t } = useI18n()
  const { favorites, toggleTeam, toggleLeague, togglePlayer } = useFavorites()
  // Absent where a star is drawn without alerts around it (tests, previews).
  const alerts = useContext(AlertsContext)
  const { name } = 'team' in props ? props.team : 'league' in props ? props.league : props.player
  const active = 'team' in props ? isFavoriteTeam(favorites, props.team.teamId)
    : 'league' in props ? isFavoriteLeague(favorites, props.league.code)
    : favoritePlayer(favorites, props.player.playerId) !== undefined
  const label = 'player' in props
    ? (active ? t.favourites.players.unfollow(name) : t.favourites.players.follow(name))
    : (active ? t.favourites.remove(name) : t.favourites.add(name))

  return (
    <button
      className={['star', `star--${props.size ?? 'small'}`, active && 'star--on'].filter(Boolean).join(' ')}
      aria-pressed={active}
      aria-label={label}
      title={label}
      onClick={event => {
        // Stars sit inside rows that are links themselves.
        event.stopPropagation()
        if ('team' in props) toggleTeam(props.team)
        else if ('league' in props) toggleLeague(props.league)
        else togglePlayer(props.player)
        if (!active && !('league' in props)) void alerts?.askPermission()
      }}
    >
      <StarIcon filled={active} size={props.size === 'large' ? 20 : 16} />
    </button>
  )
}
