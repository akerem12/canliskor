import type { ReactNode } from 'react'
import { useMemo } from 'react'
import { useAccountData } from '../account/useAccountData'
import { readDevice, writeDevice } from '../deviceStorage'
import { localizeNames, sourceLeagueName, sourceTeamName } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import { say } from '../notice'
import { useStored } from '../useStored'
import type { Favorites } from './favorites'
import {
  choose, favoritePlayer, isFavoriteLeague, isFavoriteTeam, newlyFollowed, noFavorites, parseFavorites, StorageKey, toggleLeague, toggleTeam, withoutPlayer, withPlayer,
} from './favorites'
import { MaxPlayers } from './followedPlayers'
import type { FavoritesContextValue } from './useFavorites'
import { FavoritesContext } from './useFavorites'

/** What is stored now is changed, not what this tab showed: another tab may have been faster. */
const changeOnDevice = (change: (current: Favorites) => Favorites) =>
  void writeDevice(StorageKey, JSON.stringify(change(parseFavorites(readDevice(StorageKey)))))

/**
 * The visitor's favourite teams, leagues and players: the account's while somebody is signed in, else the ones on this device.
 * Either way a click on a star shows at once everywhere on the page.
 */
export function FavoritesProvider({ children }: { children: ReactNode }) {
  const { language, t } = useI18n()
  const { mode, data, failed, change } = useAccountData()
  const stored = useStored(StorageKey)
  const onDevice = useMemo(() => parseFavorites(stored), [stored])
  const favorites = mode === 'guest' ? onDevice : data?.favorites ?? noFavorites

  // A star may be pressed while the site is in Turkish: the name is kept as the data source spells it, and
  // shown in whichever language the site is in.
  const value = useMemo<FavoritesContextValue>(() => ({
    favorites: localizeNames({
      ...favorites,
      teams: favorites.teams.map(team => (team.name ? team : { ...team, name: t.favourites.unnamedTeam })),
      players: favorites.players.map(player => (player.name ? player : { ...player, name: t.favourites.players.unnamed })),
    }, language),
    status: mode === 'guest' || data !== null ? 'ready' : failed ? 'failed' : 'loading',
    toggleTeam: shown => {
      const team = { ...shown, name: sourceTeamName(shown.name) }
      if (mode === 'guest') changeOnDevice(current => toggleTeam(current, team))
      else change({ kind: 'team', team, on: !isFavoriteTeam(favorites, team.teamId) })
    },
    toggleLeague: shown => {
      const league = { ...shown, name: sourceLeagueName(shown.code, shown.name) }
      if (mode === 'guest') changeOnDevice(current => toggleLeague(current, league))
      else change({ kind: 'league', league, on: !isFavoriteLeague(favorites, league.code) })
    },
    togglePlayer: shown => {
      const team = shown.team && { ...shown.team, name: sourceTeamName(shown.team.name), shortName: sourceTeamName(shown.team.shortName) }
      const player = newlyFollowed({ ...shown, team })
      const { playerId } = player
      const followed = favoritePlayer(favorites, playerId)
      if (!followed && favorites.players.length >= MaxPlayers) say(t.favourites.players.tooMany(MaxPlayers))
      else if (mode !== 'guest') change({ kind: 'player', player: followed ?? player, on: !followed })
      else changeOnDevice(current => ({
        ...current,
        players: favoritePlayer(current, playerId) ? withoutPlayer(current.players, playerId) : withPlayer(current.players, player),
      }))
    },
    choosePlayers: (playerIds, choice) => {
      if (mode === 'guest') changeOnDevice(current => ({ ...current, players: choose(current, playerIds, choice).reduce(withPlayer, current.players) }))
      else for (const player of choose(favorites, playerIds, choice)) change({ kind: 'player', player, on: true })
    },
  }), [favorites, language, t, mode, data, failed, change])

  return <FavoritesContext.Provider value={value}>{children}</FavoritesContext.Provider>
}
