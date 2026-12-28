import type { LineupPlayer, MatchLineups, MatchRatings, RatingPoint } from './api/types'

/** The seven colours of a rating, by the lowest rating that has each, the best first. */
export const RatingBands = [9, 8, 7, 6.5, 6, 5, 1] as const
export type RatingBand = (typeof RatingBands)[number]

/** What colours a rating. The number is always written in the colour, which alone says nothing. */
export const ratingBand = (value: number): RatingBand => RatingBands.find(from => value >= from) ?? 1

/** In fewer minutes nobody is rated by CanlıSkor. */
export const FewestMinutes = 15

const formats = new Map<string, Intl.NumberFormat>()

function format(value: number, locale: string, digits: number, signDisplay: 'auto' | 'exceptZero'): string {
  const key = `${locale}/${digits}/${signDisplay}`
  let known = formats.get(key)
  if (!known) {
    known = new Intl.NumberFormat(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits, signDisplay })
    formats.set(key, known)
  }
  return known.format(value)
}

/** "7.1", or "7,1" in Turkish. */
export const formatRating = (value: number, locale: string) => format(value, locale, 1, 'auto')

/** What a part adds or takes: "+0.45", "-0.30". */
export const formatRatingPart = (value: number, locale: string) => format(value, locale, 2, 'exceptZero')

/**
 * The ratings that belong to the newer of two details of a match. The older one's are taken only if they are newer
 * themselves, as somebody else's have a time of their own, and by the same source: the server may have turned to another.
 */
export function newerRatings(ofNewer: MatchRatings | null | undefined, ofOlder: MatchRatings | null | undefined) {
  return ofNewer && ofOlder && ofNewer.source === ofOlder.source && Date.parse(ofOlder.updatedUtc) > Date.parse(ofNewer.updatedUtc) ? ofOlder : ofNewer
}

export interface BestPlayer {
  player: LineupPlayer
  side: 'home' | 'away'
  value: number
}

/** Man of the match with their rating; null as long as there is none. */
export function bestPlayer(lineups: MatchLineups, ratings: MatchRatings | null | undefined): BestPlayer | null {
  const id = ratings?.bestPlayerId
  const value = id ? ratings.players[id]?.value : null
  if (value === null || value === undefined) return null

  for (const side of ['home', 'away'] as const) {
    const player = [...lineups[side].rows.flat(), ...lineups[side].bench].find(p => p.id === id)
    if (player) return { player, side, value }
  }
  return null
}

export interface HistoryChart {
  /** The line, as an SVG path: a rating holds until the next one. */
  path: string
  points: { minute: number; value: number; x: number; y: number }[]
  /** Where the match's 45th and last minute are. */
  ticks: { minute: number; x: number }[]
}

/** A player's rating over the match, laid out in a box of the given size. Null with fewer than two points: that is no history. */
export function historyChart(history: readonly RatingPoint[], width: number, height: number): HistoryChart | null {
  if (history.length < 2) return null

  const lastMinute = history[history.length - 1][0] > 90 ? 120 : 90
  const values = history.map(([, value]) => value)
  const middle = (Math.min(...values) + Math.max(...values)) / 2
  // At least a whole point from bottom to top, so a change of 0.1 looks as small as it is.
  const span = Math.max(1, Math.max(...values) - Math.min(...values))
  const round = (n: number) => Math.round(n * 10) / 10
  const x = (minute: number) => round((Math.min(minute, lastMinute) / lastMinute) * width)
  const y = (value: number) => round(height / 2 - ((value - middle) / span) * height)

  const points = history.map(([minute, value]) => ({ minute, value, x: x(minute), y: y(value) }))
  const path = points.map((point, i) => (i === 0 ? `M${point.x} ${point.y}` : `H${point.x}V${point.y}`)).join('')
  return { path, points, ticks: [0, 45, lastMinute].map(minute => ({ minute, x: x(minute) })) }
}

/** The point whose rating was in force at this place: the last one that isn't to the right of it. */
export function pointAt(chart: HistoryChart, x: number) {
  return chart.points.findLast(point => point.x <= x) ?? chart.points[0]
}
