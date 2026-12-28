// What an account keeps, as the page holds it, and the changes to it. Pure, so it can be tested without a page.

import type { AlertSettings, WatchedMatch } from '../alerts/alerts'
import type { Team } from '../api/types'
import type { FavoriteLeague, Favorites, FavoriteTeam } from '../favorites/favorites'
import { withoutPlayer, withPlayer } from '../favorites/favorites'
import type { FavoritePlayer } from '../favorites/followedPlayers'
import { readAlerts } from '../favorites/followedPlayers'
import type { Language } from '../i18n/language'
import type { Theme } from '../theme/theme'

/** Null is "never chosen": what this device goes by then holds. */
export interface AccountPreferences {
  language: Language | null
  theme: Theme | null
  showOdds: boolean | null
  /** Goes up with every change, so that one based on something older is noticed. */
  version: number
}

export interface AccountData {
  preferences: AccountPreferences
  favorites: Favorites
  alerts: AlertSettings
}

export type AccountChange =
  | { kind: 'team'; team: FavoriteTeam; on: boolean }
  | { kind: 'league'; league: FavoriteLeague; on: boolean }
  /** Followed with exactly these choices, or not any more. */
  | { kind: 'player'; player: FavoritePlayer; on: boolean }
  /** Null: neither picked nor muted any more. */
  | { kind: 'match'; match: WatchedMatch; preference: 'watch' | 'mute' | null }
  | { kind: 'preferences'; set: Partial<Omit<AccountPreferences, 'version'>> }

/** The answer of GET /api/me/bootstrap. */
export interface Bootstrap {
  user: { key: string }
  preferences: AccountPreferences
  favorites: {
    /** Without a name while the data source can't be asked. */
    teams: { teamId: string; leagueCode: string; name: string | null; logoUrl: string | null }[]
    leagues: FavoriteLeague[]
    /** Missing from a server that doesn't know of any yet. */
    players?: { playerId: string; leagueCode: string; alerts: string[]; muted: boolean; name?: string | null; team?: Team | null }[]
  }
  matches: { matchId: string; leagueCode: string; kickoff: string; preference: 'watch' | 'mute' }[]
}

/** @param known What the page had before: it may still know a name that the server can't tell right now. */
export function fromBootstrap({ preferences, favorites, matches }: Bootstrap, known: AccountData | null): AccountData {
  const names = new Map(known?.favorites.teams.map(team => [team.teamId, team]))
  const people = new Map(known?.favorites.players.map(player => [player.playerId, player]))
  const chosen = (kind: 'watch' | 'mute'): WatchedMatch[] => matches
    .filter(match => match.preference === kind)
    .map(match => ({ id: match.matchId, leagueCode: match.leagueCode, kickoff: match.kickoff }))
  return {
    preferences,
    favorites: {
      teams: favorites.teams.map(({ teamId, leagueCode, name, logoUrl }) => ({
        teamId, leagueCode,
        name: name ?? names.get(teamId)?.name ?? '',
        logoUrl: logoUrl ?? names.get(teamId)?.logoUrl ?? null,
      })),
      leagues: favorites.leagues,
      players: (favorites.players ?? []).map(({ playerId, leagueCode, alerts, muted, name, team }) => ({
        playerId, leagueCode, muted,
        alerts: readAlerts(alerts),
        name: name ?? people.get(playerId)?.name ?? '',
        team: team ?? people.get(playerId)?.team ?? null,
      })),
    },
    alerts: { matches: chosen('watch'), muted: chosen('mute') },
  }
}

const without = <T,>(list: T[], isIt: (entry: T) => boolean) => list.filter(entry => !isIt(entry))

/** Changes say what is wanted, not "the other way round": one that arrives twice changes nothing the second time. */
export function applyChange(data: AccountData, change: AccountChange): AccountData {
  const { favorites, alerts } = data
  switch (change.kind) {
    case 'team': {
      const others = without(favorites.teams, team => team.teamId === change.team.teamId)
      return { ...data, favorites: { ...favorites, teams: change.on ? [...others, change.team] : others } }
    }
    case 'league': {
      const others = without(favorites.leagues, league => league.code === change.league.code)
      return { ...data, favorites: { ...favorites, leagues: change.on ? [...others, change.league] : others } }
    }
    case 'player': {
      const { player, on } = change
      return { ...data, favorites: { ...favorites, players: on ? withPlayer(favorites.players, player) : withoutPlayer(favorites.players, player.playerId) } }
    }
    case 'match': {
      const { match, preference } = change
      const [watched, muted] = [alerts.matches, alerts.muted].map(list => without(list, entry => entry.id === match.id))
      return {
        ...data,
        alerts: {
          matches: preference === 'watch' ? [...watched, match] : watched,
          muted: preference === 'mute' ? [...muted, match] : muted,
        },
      }
    }
    case 'preferences':
      return { ...data, preferences: { ...data.preferences, ...change.set } }
  }
}

export const nothingYet: AccountData = {
  preferences: { language: null, theme: null, showOdds: null, version: 0 },
  favorites: { teams: [], leagues: [], players: [] },
  alerts: { matches: [], muted: [] },
}
