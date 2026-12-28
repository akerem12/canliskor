// Carrying over into an account what a guest kept on this device. Pure functions; carryOver.ts has the steps and
// TransferCard asks the question.
//
// Nothing here ever happens by itself: a device may be shared, and what is on it may be somebody else's.

import type { WatchedMatch } from '../alerts/alerts'
import type { FavoriteLeague, FavoriteTeam } from '../favorites/favorites'
import type { FavoritePlayer, PlayerAlert } from '../favorites/followedPlayers'
import { readAlerts, readPlayer, sameAlerts } from '../favorites/followedPlayers'
import type { Language } from '../i18n/language'
import type { Theme } from '../theme/theme'

/** The device's stored texts, as they are. */
export interface DeviceTexts {
  favorites: string | null
  alerts: string | null
  language: string | null
  theme: string | null
  odds: string | null
}

export interface Found {
  teams: FavoriteTeam[]
  leagues: FavoriteLeague[]
  players: FavoritePlayer[]
  matches: { match: WatchedMatch; preference: 'watch' | 'mute' }[]
  preferences: { language: Language | null; theme: Theme | null; showOdds: boolean | null }
  /** Entries that can't be read any more. They cost none of the others. */
  damaged: number
  /** Matches that kicked off more than a day ago: forgotten here as well. */
  over: number
}

/** What POST /api/me/import takes. */
export interface TransferPayload {
  teams: { teamId: string; leagueCode: string }[]
  leagues: string[]
  /** Not in one that was agreed to before players could be followed: that has to be sent again as it was. */
  players?: { playerId: string; leagueCode: string; alerts: readonly PlayerAlert[]; muted: boolean }[]
  matches: { matchId: string; leagueCode: string; kickoff: string; preference: 'watch' | 'mute' }[]
  preferences: Found['preferences']
}

export interface Rejected {
  kind: string
  id: string
  /** A code the dictionaries have words for (transfer.reasons). */
  reason: string
}

export interface TransferAnswer {
  /** Without a number of players the server doesn't know of any, and hasn't taken them. */
  added: { teams: number; leagues: number; matches: number; players?: number }
  rejected: Rejected[]
}

/** Agreed to, and not known to have arrived. It is sent again exactly as it is, so that it counts once. */
export interface AgreedTransfer {
  importId: string
  payload: TransferPayload
}

/** What this device remembers about transfers, by account (User.key). */
export interface TransferNotes {
  agreed: Record<string, AgreedTransfer>
  /** The entries that were asked about already. Only something new is asked about again. */
  answered: Record<string, string[]>
}

export const TransferStorageKey = 'canliskor.import.v1'

const MatchLifeMs = 24 * 60 * 60 * 1000

/** Beyond this the server refuses a transfer altogether. Nobody has as many; what is over stays on the device. */
const Most = { teams: 400, leagues: 100, matches: 400, players: 200 }

/** The last moment that is written with a four-digit year. */
const LastDate = Date.UTC(9999, 11, 31)

const isText = (value: unknown): value is string => typeof value === 'string' && value.length > 0 && value.length <= 200

type Entry = Partial<Record<string, unknown>> | null

/** Null if it can't be read at all, or isn't what is stored under this key. */
function parse(stored: string | null): Record<string, unknown> | null {
  if (!stored) return {}
  try {
    const raw: unknown = JSON.parse(stored)
    return typeof raw === 'object' && raw !== null && !Array.isArray(raw) ? raw as Record<string, unknown> : null
  } catch {
    return null
  }
}

export function findOnDevice(texts: DeviceTexts, now: number): Found {
  const [favorites, alerts] = [parse(texts.favorites), parse(texts.alerts)]
  let damaged = Number(favorites === null) + Number(alerts === null)
  let over = 0

  const listOf = (value: unknown): Entry[] => {
    if (Array.isArray(value)) return value as Entry[]
    if (value !== undefined && value !== null) damaged++
    return []
  }
  /** Every entry on its own, and each id once. */
  const collect = <T,>(list: unknown, read: (entry: NonNullable<Entry>) => { id: string; value: T } | null, into = new Map<string, T>()) => {
    for (const entry of listOf(list)) {
      const found = typeof entry === 'object' && entry !== null ? read(entry) : null
      if (found === null) damaged++
      else if (!into.has(found.id)) into.set(found.id, found.value)
    }
    return into
  }

  const teams = collect<FavoriteTeam>(favorites?.teams, ({ teamId, leagueCode, name, logoUrl }) =>
    isText(teamId) && isText(leagueCode)
      // The server knows the names itself; here it is only for the report.
      ? { id: teamId, value: { teamId, leagueCode, name: isText(name) ? name : teamId, logoUrl: isText(logoUrl) ? logoUrl : null } }
      : null)
  const leagues = collect<FavoriteLeague>(favorites?.leagues, ({ code, name }) =>
    isText(code) ? { id: code, value: { code, name: isText(name) ? name : code } } : null)

  const players = collect<FavoritePlayer>(favorites?.players, entry => {
    const player = readPlayer(entry)
    return player && isText(player.leagueCode) ? { id: player.playerId, value: { ...player, name: player.name || player.playerId } } : null
  })

  const matchesOf = (preference: 'watch' | 'mute') => ({ id, leagueCode, kickoff }: NonNullable<Entry>) => {
    const at = isText(kickoff) ? Date.parse(kickoff) : NaN
    return isText(id) && isText(leagueCode) && at <= LastDate
      ? { id, value: { match: { id, leagueCode, kickoff: at > 0 ? new Date(at).toISOString() : '' }, preference, at } }
      : null
  }
  // The muted ones first: where a match is in both lists, the mute counts.
  const matches = collect(alerts?.matches, matchesOf('watch'), collect(alerts?.muted, matchesOf('mute')))
  for (const [id, { at }] of matches) {
    if (now - at < MatchLifeMs) continue
    matches.delete(id)
    over++
  }

  return {
    teams: [...teams.values()],
    leagues: [...leagues.values()],
    players: [...players.values()],
    matches: [...matches.values()].map(({ match, preference }) => ({ match, preference })),
    preferences: {
      language: texts.language === 'tr' || texts.language === 'en' ? texts.language : null,
      // Earlier versions wrote "dark" and "off" down without anybody having chosen them. Only the others are a choice.
      theme: texts.theme === 'light' ? 'light' : null,
      showOdds: texts.odds === 'on' ? true : null,
    },
    damaged,
    over,
  }
}

/** Whether there is anything to ask about. A language alone is no reason to: the device goes on using it anyway. */
export const isAnything = (found: Found) => found.teams.length + found.leagues.length + found.players.length + found.matches.length > 0

export const entriesOf = (found: Found): string[] => [
  ...found.teams.map(team => `team:${team.teamId}`),
  ...found.leagues.map(league => `league:${league.code}`),
  ...found.players.map(player => `player:${player.playerId}`),
  ...found.matches.map(({ match }) => `match:${match.id}`),
]

export const payloadOf = (found: Found): TransferPayload => ({
  teams: found.teams.slice(0, Most.teams).map(({ teamId, leagueCode }) => ({ teamId, leagueCode })),
  leagues: found.leagues.slice(0, Most.leagues).map(league => league.code),
  players: found.players.slice(0, Most.players).map(({ playerId, leagueCode, alerts, muted }) => ({ playerId, leagueCode, alerts, muted })),
  matches: found.matches.slice(0, Most.matches).map(({ match, preference }) =>
    ({ matchId: match.id, leagueCode: match.leagueCode, kickoff: match.kickoff, preference })),
  preferences: found.preferences,
})

/** Only an answer that is certainly the server's counts: what was sent is taken off this device because of it. */
export function isAnswer(answer: unknown): answer is TransferAnswer {
  const { added, rejected } = (answer ?? {}) as Partial<TransferAnswer>
  return typeof added === 'object' && added !== null
    && [added.teams, added.leagues, added.matches].every(count => typeof count === 'number')
    && Array.isArray(rejected) && rejected.every(entry => typeof entry?.kind === 'string' && typeof entry.id === 'string')
}

/**
 * The device's favourites and matches without what has arrived in the account. Everything else stays as it is:
 * entries that were refused, that can't be read, and that were added or changed since.
 */
export function withoutTransferred(
  texts: Pick<DeviceTexts, 'favorites' | 'alerts'>, payload: TransferPayload, rejected: Rejected[],
): Pick<DeviceTexts, 'favorites' | 'alerts'> {
  const refused = new Set(rejected.map(entry => `${entry.kind}:${entry.id}`))
  const arrived = (kind: string, ids: string[]) => new Set(ids.filter(id => !refused.has(`${kind}:${id}`)))
  const teams = arrived('team', payload.teams.map(team => team.teamId))
  const leagues = arrived('league', payload.leagues)
  const matches = arrived('match', payload.matches.map(match => match.matchId))
  const playersSent = new Map((payload.players ?? []).map(player => [player.playerId, player]))
  const players = arrived('player', [...playersSent.keys()])
  const sentAs = new Map(payload.matches.map(match => [match.matchId, match.preference]))

  const without = (list: unknown, isGone: (entry: NonNullable<Entry>) => boolean) =>
    (Array.isArray(list) ? (list as Entry[]).filter(entry => !(typeof entry === 'object' && entry !== null && isGone(entry))) : list)
  const textOf = (raw: Record<string, unknown>) =>
    (Object.values(raw).some(value => (Array.isArray(value) ? value.length > 0 : value !== null && value !== undefined)) ? JSON.stringify(raw) : null)

  const favorites = parse(texts.favorites)
  const alerts = parse(texts.alerts)
  const mutedNow = new Set((Array.isArray(alerts?.muted) ? alerts.muted as Entry[] : []).map(entry => entry?.id))
  const isGone = ({ id }: NonNullable<Entry>) =>
    typeof id === 'string' && matches.has(id) && sentAs.get(id) === (mutedNow.has(id) ? 'mute' : 'watch')
  /** With the same choices as were sent; what was chosen since isn't in the account. */
  const isPlayerGone = ({ playerId, alerts: chosen, muted }: NonNullable<Entry>) => {
    const sent = playersSent.get(playerId as string)
    return sent !== undefined && players.has(sent.playerId) && sent.muted === (muted === true) && sameAlerts(sent.alerts, readAlerts(chosen))
  }
  return {
    favorites: favorites === null ? texts.favorites : textOf({
      ...favorites,
      teams: without(favorites.teams, ({ teamId }) => teams.has(teamId as string)),
      leagues: without(favorites.leagues, ({ code }) => leagues.has(code as string)),
      players: without(favorites.players, isPlayerGone),
    }),
    alerts: alerts === null ? texts.alerts : textOf({ ...alerts, matches: without(alerts.matches, isGone), muted: without(alerts.muted, isGone) }),
  }
}

export function parseNotes(stored: string | null): TransferNotes {
  const raw = parse(stored)
  const table = (value: unknown) => (typeof value === 'object' && value !== null ? Object.entries(value as Record<string, unknown>) : [])
  return {
    agreed: Object.fromEntries(table(raw?.agreed).filter((entry): entry is [string, AgreedTransfer] => {
      const { importId, payload } = (entry[1] ?? {}) as Partial<AgreedTransfer>
      return typeof importId === 'string' && Array.isArray(payload?.teams) && Array.isArray(payload.leagues) && Array.isArray(payload.matches)
        && (payload.players === undefined || Array.isArray(payload.players))
    })),
    answered: Object.fromEntries(table(raw?.answered).filter((entry): entry is [string, string[]] => Array.isArray(entry[1]))),
  }
}

/** Null if there is nothing to remember. */
export const notesText = (notes: TransferNotes): string | null =>
  (Object.keys(notes.agreed).length + Object.keys(notes.answered).length === 0 ? null : JSON.stringify(notes))
