// Favourite teams, leagues and players: the data and the pure operations on it. Kept free of React and of the browser's
// storage so it can be unit-tested; FavoritesProvider.tsx adds both.

import type { FavoritePlayer, PlayerChoice, PlayerToFollow } from './followedPlayers'
import { allAlerts, readPlayer } from './followedPlayers'

/** Enough to show the team without asking the server: its page link, name and crest. */
export interface FavoriteTeam {
  /** The league the team was starred in; its page is opened under this league. */
  leagueCode: string
  teamId: string
  name: string
  logoUrl: string | null
}

export interface FavoriteLeague {
  code: string
  name: string
}

export interface Favorites {
  teams: FavoriteTeam[]
  leagues: FavoriteLeague[]
  players: FavoritePlayer[]
}

export const noFavorites: Favorites = { teams: [], leagues: [], players: [] }

export const StorageKey = 'canliskor.favorites.v1'

const isString = (value: unknown): value is string => typeof value === 'string' && value.length > 0

/**
 * Reads what was stored. Anything missing, damaged or written by something else is dropped entry by entry,
 * so one bad entry (or an edited value) never costs the visitor the rest of their favourites.
 */
export function parseFavorites(stored: string | null): Favorites {
  if (!stored) return noFavorites

  let raw: unknown
  try {
    raw = JSON.parse(stored)
  } catch {
    return noFavorites
  }
  if (typeof raw !== 'object' || raw === null) return noFavorites

  // Stored before players could be followed, there are none.
  const { teams, leagues, players } = raw as { teams?: unknown; leagues?: unknown; players?: unknown }
  return {
    teams: (Array.isArray(teams) ? teams : [])
      .filter((t): t is FavoriteTeam => isString(t?.leagueCode) && isString(t?.teamId) && isString(t?.name))
      .map(t => ({ leagueCode: t.leagueCode, teamId: t.teamId, name: t.name, logoUrl: isString(t.logoUrl) ? t.logoUrl : null })),
    leagues: (Array.isArray(leagues) ? leagues : [])
      .filter((l): l is FavoriteLeague => isString(l?.code) && isString(l?.name))
      .map(l => ({ code: l.code, name: l.name })),
    players: (Array.isArray(players) ? players : []).map(readPlayer).filter(player => player !== null),
  }
}

export const isFavoriteTeam = (favorites: Favorites, teamId: string) => favorites.teams.some(t => t.teamId === teamId)

export const isFavoriteLeague = (favorites: Favorites, code: string) => favorites.leagues.some(l => l.code === code)

export const favoritePlayer = (favorites: Favorites, playerId: string) => favorites.players.find(player => player.playerId === playerId)

/** Adds the team, or removes it if it is already there. A team is one favourite whichever league it was starred in. */
export function toggleTeam(favorites: Favorites, team: FavoriteTeam): Favorites {
  return {
    ...favorites,
    teams: isFavoriteTeam(favorites, team.teamId)
      ? favorites.teams.filter(t => t.teamId !== team.teamId)
      : [...favorites.teams, team],
  }
}

/** Adds the league, or removes it if it is already there. */
export function toggleLeague(favorites: Favorites, league: FavoriteLeague): Favorites {
  return {
    ...favorites,
    leagues: isFavoriteLeague(favorites, league.code)
      ? favorites.leagues.filter(l => l.code !== league.code)
      : [...favorites.leagues, league],
  }
}

/** With this one in it as given: in the place it had, else last. */
export const withPlayer = (players: FavoritePlayer[], player: FavoritePlayer): FavoritePlayer[] =>
  (players.some(other => other.playerId === player.playerId)
    ? players.map(other => (other.playerId === player.playerId ? player : other))
    : [...players, player])

export const withoutPlayer = (players: FavoritePlayer[], playerId: string) => players.filter(player => player.playerId !== playerId)

/** Followed from now on, everything about them: whoever wants less can say so afterwards. */
export const newlyFollowed = ({ playerId, leagueCode, name, team }: PlayerToFollow): FavoritePlayer =>
  ({ playerId, leagueCode, name, team, alerts: allAlerts, muted: false })

export const choose = (favorites: Favorites, playerIds: readonly string[], choice: PlayerChoice): FavoritePlayer[] =>
  favorites.players.filter(player => playerIds.includes(player.playerId)).map(player => ({ ...player, ...choice }))
