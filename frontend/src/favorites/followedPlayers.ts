// The players somebody follows: what is kept of each, and what can be chosen for them. Pure, like favorites.ts.

import type { Team } from '../api/types'

/** What there is to hear about a player, each on its own. The server's names for them (PlayerAlertNames). */
export type PlayerAlert = 'start' | 'bench' | 'on' | 'goal' | 'assist' | 'card' | 'off' | 'rating' | 'best'

/** In the order they are shown, and may happen: before, during and after the match. */
export const alertGroups = {
  lineup: ['start', 'bench'],
  match: ['on', 'goal', 'assist', 'card', 'off'],
  after: ['rating', 'best'],
} as const satisfies Record<string, readonly PlayerAlert[]>

export const allAlerts: readonly PlayerAlert[] = [...alertGroups.lineup, ...alertGroups.match, ...alertGroups.after]

/** These need player ratings, which a server may have switched off. */
export const ratingAlerts: ReadonlySet<PlayerAlert> = new Set(alertGroups.after)

/** As many as the server takes for one browser or account. */
export const MaxPlayers = 100

export interface FavoritePlayer {
  /** The person's, whichever club they play for: a transfer changes nothing here. */
  playerId: string
  /** The league they were found in; their profile is asked for under it. */
  leagueCode: string
  /** Empty while it isn't known. */
  name: string
  /** Their club when they were starred. Shown only until the present one is known. */
  team: Team | null
  alerts: readonly PlayerAlert[]
  /** Sends nothing for now. What was chosen stays. */
  muted: boolean
}

/** What a player is starred with. */
export type PlayerToFollow = Pick<FavoritePlayer, 'playerId' | 'leagueCode' | 'name' | 'team'>

export type PlayerChoice = Partial<Pick<FavoritePlayer, 'alerts' | 'muted'>>

/** Nothing is sent for them, for whichever reason. */
export const isSilent = ({ muted, alerts }: Pick<FavoritePlayer, 'alerts' | 'muted'>) => muted || alerts.length === 0

const isText = (value: unknown): value is string => typeof value === 'string' && value.length > 0

/** The known ones among them, each once and in their order. A list that isn't one is everything, as for a new player. */
export const readAlerts = (value: unknown): readonly PlayerAlert[] =>
  (Array.isArray(value) ? allAlerts.filter(alert => value.includes(alert)) : allAlerts)

/** One stored entry; null if it can't be used. The server turns a list with anything but a number in it away as a whole. */
export function readPlayer(entry: unknown): FavoritePlayer | null {
  if (typeof entry !== 'object' || entry === null) return null
  const { playerId, leagueCode, name, team, alerts, muted } = entry as Record<string, unknown>
  if (!isText(playerId) || !/^[0-9]{1,15}$/.test(playerId) || !isText(leagueCode)) return null

  const club = (typeof team === 'object' && team !== null ? team : {}) as Record<string, unknown>
  return {
    playerId, leagueCode,
    name: isText(name) ? name : '',
    team: isText(club.id) && isText(club.name)
      ? { id: club.id, name: club.name, shortName: isText(club.shortName) ? club.shortName : club.name, logoUrl: isText(club.logoUrl) ? club.logoUrl : null }
      : null,
    alerts: readAlerts(alerts),
    muted: muted === true,
  }
}

/** The bell: silent, or as chosen again. For a player nothing was chosen for, it is everything. */
export const toggleSilence = (player: Pick<FavoritePlayer, 'alerts' | 'muted'>): PlayerChoice =>
  (!isSilent(player) ? { muted: true } : { muted: false, alerts: player.alerts.length === 0 ? allAlerts : player.alerts })

/** With this one the other way round, always in the same order. */
export const toggleAlert = (alerts: readonly PlayerAlert[], alert: PlayerAlert): readonly PlayerAlert[] =>
  allAlerts.filter(other => (other === alert) !== alerts.includes(other))

export const sameAlerts = (a: readonly PlayerAlert[], b: readonly PlayerAlert[]) => a.length === b.length && a.every(alert => b.includes(alert))
