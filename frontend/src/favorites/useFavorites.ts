import { createContext, useContext } from 'react'
import type { FavoriteLeague, FavoriteTeam, Favorites } from './favorites'
import type { PlayerChoice, PlayerToFollow } from './followedPlayers'

export interface FavoritesContextValue {
  favorites: Favorites
  /** Until it is "ready", no favourites means that they aren't known yet. A guest's always are. */
  status: 'ready' | 'loading' | 'failed'
  toggleTeam: (team: FavoriteTeam) => void
  toggleLeague: (league: FavoriteLeague) => void
  togglePlayer: (player: PlayerToFollow) => void
  /** What is wanted of these players, who are followed already. */
  choosePlayers: (playerIds: readonly string[], choice: PlayerChoice) => void
}

export const FavoritesContext = createContext<FavoritesContextValue | null>(null)

/** The visitor's favourite teams, leagues and players, and the actions on them. See FavoritesProvider. */
export function useFavorites(): FavoritesContextValue {
  const value = useContext(FavoritesContext)
  if (!value) throw new Error('useFavorites must be used inside <FavoritesProvider>')
  return value
}
