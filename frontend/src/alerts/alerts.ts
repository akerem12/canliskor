// Match alerts: which updates deserve a notification, what it says, and which single matches the visitor picked.
// Favourite teams always alert: starring a team is asking to hear about it. One of their matches can be muted on
// its own, and the team stays a favourite.
// Pure and free of the browser's Notification API and storage, so it can be unit-tested; useAlertsController adds both.

import type { Match, MatchUpdatedMessage } from '../api/types'
import type { FavoritePlayer } from '../favorites/followedPlayers'
import { isSilent } from '../favorites/followedPlayers'
import type { Dictionary } from '../i18n/en'
import { en } from '../i18n/en'
import type { QuietHours } from './quietHours'

/** What a notification shows. */
export interface Alert {
  title: string
  body: string
  /** Notifications with the same tag replace each other, so one event never shows twice. */
  tag: string
}

/** A single match the visitor asked to be told about, whoever plays in it. */
export interface WatchedMatch {
  id: string
  leagueCode: string
  /** Kept so finished matches can be forgotten. */
  kickoff: string
}

/**
 * What the visitor asked for beyond their favourite teams (which always alert; favourite leagues never do, that
 * would be every goal of a league): single matches picked with the bell, and matches of a favourite team muted
 * with it.
 */
export interface AlertSettings {
  matches: WatchedMatch[]
  muted: WatchedMatch[]
}

export const noAlerts: AlertSettings = { matches: [], muted: [] }

export const AlertsStorageKey = 'canliskor.alerts.v1'

/** A watched match is forgotten this long after kickoff: by then it is over, extra time included. */
const ForgetAfterMs = 24 * 60 * 60 * 1000

const isString = (value: unknown): value is string => typeof value === 'string' && value.length > 0

/**
 * Reads what was stored; anything missing or damaged is dropped, and matches long over are forgotten. Switches
 * stored by earlier versions (team alerts, reminder, line-ups) are ignored: all of that is simply on now.
 */
export function parseAlertSettings(stored: string | null, now: number): AlertSettings {
  if (!stored) return noAlerts

  let raw: unknown
  try {
    raw = JSON.parse(stored)
  } catch {
    return noAlerts
  }
  if (typeof raw !== 'object' || raw === null) return noAlerts

  const { matches, muted } = raw as Record<string, unknown>
  const recent = (list: unknown) => (Array.isArray(list) ? list : [])
    .filter((m): m is WatchedMatch => isString(m?.id) && isString(m?.leagueCode) && isString(m?.kickoff))
    .map(m => ({ id: m.id, leagueCode: m.leagueCode, kickoff: m.kickoff }))
    .filter(m => now - Date.parse(m.kickoff) < ForgetAfterMs)
  return { matches: recent(matches), muted: recent(muted) }
}

export const isMatchWatched = (settings: AlertSettings, matchId: string) => settings.matches.some(m => m.id === matchId)

export const isMatchMuted = (settings: AlertSettings, matchId: string) => settings.muted.some(m => m.id === matchId)

/** True if one of the teams is a favourite: then the match alerts unless it is muted. */
export const isFavoriteMatch = (match: Match, favoriteTeamIds: ReadonlySet<string>) =>
  favoriteTeamIds.has(match.homeTeam.id) || favoriteTeamIds.has(match.awayTeam.id)

const entry = (match: Match): WatchedMatch => ({ id: match.id, leagueCode: match.leagueCode, kickoff: match.kickoff })

/**
 * The bell. On a favourite team's match it mutes the match, or unmutes it, and the team stays a favourite; on any
 * other match it starts watching it, or stops.
 */
export function toggleMatch(settings: AlertSettings, match: Match, favoriteTeamIds: ReadonlySet<string> = new Set()): AlertSettings {
  if (isFavoriteMatch(match, favoriteTeamIds)) {
    return isMatchMuted(settings, match.id)
      ? { ...settings, muted: settings.muted.filter(m => m.id !== match.id) }
      : { matches: settings.matches.filter(m => m.id !== match.id), muted: [...settings.muted, entry(match)] }
  }

  return {
    matches: isMatchWatched(settings, match.id)
      ? settings.matches.filter(m => m.id !== match.id)
      : [...settings.matches, entry(match)],
    // A mute is about a favourite's match; one left over from a team no longer starred means nothing.
    muted: settings.muted.filter(m => m.id !== match.id),
  }
}

/** True if an update of this match should notify: it is watched or a favourite team plays, and it isn't muted. */
export function wantsAlert(match: Match, settings: AlertSettings, favoriteTeamIds: ReadonlySet<string>): boolean {
  return !isMatchMuted(settings, match.id) && (isMatchWatched(settings, match.id) || isFavoriteMatch(match, favoriteTeamIds))
}

/** What the server is asked to send this browser; see push.ts. */
export interface PushWishes {
  language: string
  teamIds: string[]
  matchIds: string[]
  /** Matches of a favourite team that send nothing. */
  mutedMatchIds: string[]
  /** Which news of which players. Those that send nothing aren't in it. */
  players: { id: string; alerts: string[] }[]
  kickoffReminder: boolean
  lineupAlerts: boolean
  /** The hours in which nothing is sent; left out if there are none. */
  quietHours?: QuietHours
  /** The notifications mustn't say how a match stands. */
  hideScores?: true
}

/** What this device is set to, whoever uses it. */
export interface DeviceWishes {
  quietHours: QuietHours | null
  hideScores: boolean
}

const plainDevice: DeviceWishes = { quietHours: null, hideScores: false }

/** Only what is switched on: a server that doesn't know of it yet is told nothing new by everybody else. */
const ofDevice = ({ quietHours, hideScores }: DeviceWishes): Pick<PushWishes, 'quietHours' | 'hideScores'> =>
  ({ ...(quietHours && { quietHours }), ...(hideScores && { hideScores }) })

/**
 * What to ask the server for: everything it sends (reminder, line-ups, kick-off, goals, missed penalties, red
 * cards, half time, full time), for the favourite teams and the watched matches, and of the players followed what was
 * chosen. Null if there is nothing of all that, so the browser needn't be subscribed at all.
 */
export function pushWishes(
  settings: AlertSettings, favoriteTeamIds: ReadonlySet<string>, followed: readonly FavoritePlayer[], language: string, device = plainDevice,
): PushWishes | null {
  const teamIds = [...favoriteTeamIds].sort()
  const matchIds = settings.matches.map(m => m.id)
  const players = followed.filter(player => !isSilent(player))
    .map(({ playerId, alerts }) => ({ id: playerId, alerts: [...alerts] }))
    .sort((a, b) => a.id.localeCompare(b.id))
  if (teamIds.length + matchIds.length + players.length === 0) return null

  const mutedMatchIds = settings.muted.map(m => m.id)
  return { language, teamIds, matchIds, mutedMatchIds, players, kickoffReminder: true, lineupAlerts: true, ...ofDevice(device) }
}

/**
 * The same for somebody who is signed in. Which teams, matches and players it is about, the server takes from the account, so
 * nothing of that is sent. There is always something to ask for: a team may be starred on another device any time.
 */
export const accountWishes = (language: string, device = plainDevice): PushWishes =>
  ({ language, teamIds: [], matchIds: [], mutedMatchIds: [], players: [], kickoffReminder: true, lineupAlerts: true, ...ofDevice(device) })

const minuteOf = (clock: string | null) => {
  const minute = parseInt(clock ?? '', 10)
  return Number.isNaN(minute) ? null : minute
}

/**
 * Turns a pushed update into the alert to show: a goal, kick-off, half time, the second half, full time, or a
 * match called off. Null for updates that are no news (the clock moving).
 * @param previous The match as it was before the update, if known. Without it a "now live" update can't be told
 *   apart from the second half starting, so it only counts as kick-off in the first minutes.
 * @param t The words of the language to say it in.
 */
export function describeUpdate(previous: Match | undefined, message: MatchUpdatedMessage, t: Dictionary = en): Alert | null {
  const { match } = message
  const teams = t.match.versus(match.homeTeam.shortName, match.awayTeam.shortName)
  const score = match.score ? `${match.homeTeam.shortName} ${match.score.home} - ${match.score.away} ${match.awayTeam.shortName}` : teams
  const minute = match.clock ? `${match.clock} · ` : ''

  if (message.scoreChanged && match.score) {
    const before = previous?.score
    const goalsBefore = before ? before.home + before.away : null
    const goalsNow = match.score.home + match.score.away
    // A goal taken back (VAR) lowers the total.
    if (goalsBefore !== null && goalsNow < goalsBefore) {
      return { title: t.alerts.goalRuledOut, body: score, tag: `${match.id}:score:${goalsNow}:out` }
    }

    const scorer = before && match.score.home > before.home ? match.homeTeam.shortName
      : before && match.score.away > before.away ? match.awayTeam.shortName
      : null
    return { title: scorer ? t.alerts.goalFor(scorer) : t.alerts.goal, body: `${minute}${score}`, tag: `${match.id}:score:${goalsNow}` }
  }

  if (!message.statusChanged) return null

  switch (match.status) {
    case 'Live': {
      const secondHalf = previous ? previous.status === 'HalfTime' : (minuteOf(match.clock) ?? 0) >= 45
      if (secondHalf) return { title: t.alerts.secondHalf, body: score, tag: `${match.id}:second-half` }
      // Without the previous state, a match well into the first half is no longer "just kicked off".
      if (!previous && (minuteOf(match.clock) ?? 0) > 5) return null
      return { title: t.alerts.kickOff, body: teams, tag: `${match.id}:kickoff` }
    }
    case 'HalfTime':
      return { title: t.alerts.halfTime, body: score, tag: `${match.id}:half-time` }
    case 'Finished':
      return { title: t.alerts.fullTime, body: score, tag: `${match.id}:full-time` }
    case 'Postponed':
      return { title: t.alerts.postponed, body: teams, tag: `${match.id}:postponed` }
    case 'Cancelled':
      return { title: t.alerts.cancelled, body: teams, tag: `${match.id}:cancelled` }
    default:
      return null
  }
}

/**
 * The same for whoever hides scores. Of a goal it doesn't say what happened, nor to whom: that would be the score, too.
 * Its tag is always the same, so that nobody can count along.
 */
export function withoutScore(alert: Alert, match: Match, t: Dictionary = en): Alert {
  const teams = t.match.versus(match.homeTeam.shortName, match.awayTeam.shortName)
  return alert.tag.startsWith(`${match.id}:score:`)
    ? { title: teams, body: t.alerts.news, tag: `${match.id}:news` }
    : { ...alert, body: teams }
}
