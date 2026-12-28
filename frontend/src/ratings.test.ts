import { describe, expect, it } from 'vitest'
import type { LineupPlayer, MatchLineups, MatchRatings, RatingPoint } from './api/types'
import { bestPlayer, formatRating, formatRatingPart, historyChart, newerRatings, pointAt, ratingBand } from './ratings'

const ratings = (updatedUtc: string, overrides: Partial<MatchRatings> = {}): MatchRatings =>
  ({ source: 'ApiFootball', version: null, updatedUtc, isFinal: false, bestPlayerId: null, players: {}, ...overrides })

describe('a rating as a number', () => {
  it('has one digit, in the way of the language', () => {
    expect(formatRating(7, 'en-GB')).toBe('7.0')
    expect(formatRating(7.1, 'tr-TR')).toBe('7,1')
    expect(formatRating(10, 'tr-TR')).toBe('10,0')
  })

  it('says whether a part adds or takes', () => {
    expect(formatRatingPart(0.45, 'en-GB')).toBe('+0.45')
    expect(formatRatingPart(-0.3, 'en-GB')).toBe('-0.30')
  })

  it('gets its colour by what is written: the border itself belongs to the better one', () => {
    expect([10, 9, 8.9, 8, 7.9, 7, 6.9, 6.5, 6.4, 6, 5.9, 5, 4.9, 1].map(ratingBand)).toEqual([9, 9, 8, 8, 7, 7, 6.5, 6.5, 6, 6, 5, 5, 1, 1])
  })
})

describe('newerRatings', () => {
  const early = ratings('2026-12-27T14:20:00Z')
  const late = ratings('2026-12-27T14:25:00.5+00:00')

  it('takes the later ones, whichever detail they came with', () => {
    expect(newerRatings(early, late)).toBe(late)
    expect(newerRatings(late, early)).toBe(late)
  })

  it('goes with the newer detail when the source is another, or there is nothing to compare', () => {
    const ours = ratings('2026-12-27T14:22:00Z', { source: 'CanliSkor', version: '2' })
    expect(newerRatings(ours, late)).toBe(ours)
    expect(newerRatings(early, null)).toBe(early)
    expect(newerRatings(null, early)).toBeNull()
    expect(newerRatings(undefined, undefined)).toBeUndefined()
  })
})

describe('bestPlayer', () => {
  const player = (id: string) => ({ id, name: id }) as LineupPlayer
  const lineups = {
    home: { rows: [[player('1')], [player('2')]], bench: [player('3')] },
    away: { rows: [[player('4')]], bench: [player('5')] },
  } as unknown as MatchLineups
  const players = { 2: { value: 8.1, history: [], parts: null }, 5: { value: 7.9, history: [], parts: null } }

  it('is found on the pitch and on the bench of either team', () => {
    expect(bestPlayer(lineups, ratings('', { bestPlayerId: '2', players }))).toMatchObject({ player: { id: '2' }, side: 'home', value: 8.1 })
    expect(bestPlayer(lineups, ratings('', { bestPlayerId: '5', players }))).toMatchObject({ player: { id: '5' }, side: 'away', value: 7.9 })
  })

  it('is nobody without ratings, before the end, or if the line-ups do not know them', () => {
    expect(bestPlayer(lineups, null)).toBeNull()
    expect(bestPlayer(lineups, ratings('', { players }))).toBeNull()
    expect(bestPlayer(lineups, ratings('', { bestPlayerId: '9', players: { 9: { value: 9, history: [], parts: null } } }))).toBeNull()
  })
})

describe('historyChart', () => {
  const history: RatingPoint[] = [[15, 6.6], [45, 7.1], [60, 6.1]]

  it('needs two points to be a history', () => {
    expect(historyChart([], 300, 40)).toBeNull()
    expect(historyChart([[12, 6.7]], 300, 40)).toBeNull()
  })

  it('holds a rating until the next one', () => {
    const chart = historyChart(history, 300, 40)!
    expect(chart.points.map(p => [p.x, p.y])).toEqual([[50, 20], [150, 0], [200, 40]])
    expect(chart.path).toBe('M50 20H150V0H200V40')
    expect(chart.ticks).toEqual([{ minute: 0, x: 0 }, { minute: 45, x: 150 }, { minute: 90, x: 300 }])
  })

  it('leaves a small change small', () => {
    const [first, second] = historyChart([[10, 6.5], [20, 6.6]], 300, 40)!.points
    expect(first.y - second.y).toBe(4)
  })

  it('makes room for extra time', () => {
    const chart = historyChart([[80, 6.5], [118, 7]], 300, 40)!
    expect(chart.ticks[chart.ticks.length - 1]).toEqual({ minute: 120, x: 300 })
    expect(chart.points[1].x).toBe(295)
  })

  it('tells what the rating was at any place', () => {
    const chart = historyChart(history, 300, 40)!
    expect([0, 50, 149, 150, 300].map(x => pointAt(chart, x).value)).toEqual([6.6, 6.6, 6.6, 7.1, 6.1])
  })
})
