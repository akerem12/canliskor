import { describe, expect, it } from 'vitest'
import type { LineupPlayer, PlayerStats } from './api/types'
import { calculatePlayerRating, formatRating, ratingTier } from './rating'

const zeroStats: PlayerStats = {
  goals: 0,
  assists: 0,
  shots: 0,
  shotsOnTarget: 0,
  foulsCommitted: 0,
  foulsSuffered: 0,
  offsides: 0,
  yellowCards: 0,
  redCards: 0,
  ownGoals: 0,
  saves: 0,
  goalsConceded: 0,
}

function makePlayer(overrides: Omit<Partial<LineupPlayer>, 'stats'> & { stats?: Partial<PlayerStats> } = {}): LineupPlayer {
  return {
    id: 'p1',
    name: 'Test Player',
    shortName: 'T. Player',
    jersey: '10',
    position: 'Forward',
    cameOnAt: null,
    wentOffAt: null,
    sentOffAt: null,
    minutesPlayed: 90,
    ...overrides,
    stats: { ...zeroStats, ...overrides.stats },
  }
}

describe('ratingTier', () => {
  it('maps every exact color threshold requested', () => {
    expect(ratingTier(9.5)).toBe('elite')
    expect(ratingTier(9.0)).toBe('elite')
    expect(ratingTier(8.9)).toBe('great')
    expect(ratingTier(8.0)).toBe('great')
    expect(ratingTier(7.9)).toBe('very-good')
    expect(ratingTier(7.5)).toBe('very-good')
    expect(ratingTier(7.4)).toBe('good')
    expect(ratingTier(7.0)).toBe('good')
    expect(ratingTier(6.9)).toBe('average')
    expect(ratingTier(6.5)).toBe('average')
    expect(ratingTier(6.4)).toBe('below')
    expect(ratingTier(6.0)).toBe('below')
    expect(ratingTier(5.9)).toBe('poor')
    expect(ratingTier(4.2)).toBe('poor')
  })
})

describe('calculatePlayerRating', () => {
  it('returns null before kickoff or for unused substitutes', () => {
    expect(calculatePlayerRating(makePlayer({ minutesPlayed: 0 }), { teamGoals: 0, opponentGoals: 0, matchStarted: true })).toBeNull()
    expect(calculatePlayerRating(makePlayer({ minutesPlayed: null }), { teamGoals: 0, opponentGoals: 0, matchStarted: true })).toBeNull()
    expect(calculatePlayerRating(makePlayer({ minutesPlayed: 90 }), { teamGoals: 0, opponentGoals: 0, matchStarted: false })).toBeNull()
  })

  it('starts every player at 6.5 on a quiet draw', () => {
    const rating = calculatePlayerRating(makePlayer(), { teamGoals: 1, opponentGoals: 1, matchStarted: true })
    expect(rating).toBe(6.5)
    expect(formatRating(rating!)).toBe('6.5')
    expect(ratingTier(rating!)).toBe('average')
  })

  it('rewards multi-goal and assist performances into elite (9.0+)', () => {
    const rating = calculatePlayerRating(
      makePlayer({ stats: { goals: 2, assists: 1, shots: 4, shotsOnTarget: 3 } }),
      { teamGoals: 3, opponentGoals: 0, matchStarted: true },
    )
    expect(rating).toBeGreaterThanOrEqual(9.0)
    expect(ratingTier(rating!)).toBe('elite')
  })

  it('rewards a goalkeeper with clean sheet and saves into great (8.0+)', () => {
    const rating = calculatePlayerRating(
      makePlayer({ position: 'Goalkeeper', stats: { saves: 5, goalsConceded: 0 } }),
      { teamGoals: 2, opponentGoals: 0, matchStarted: true },
    )
    expect(rating).toBeGreaterThanOrEqual(8.0)
    expect(ratingTier(rating!)).toBe('great')
  })

  it('penalizes red card or own goal below 6.0 (red)', () => {
    const red = calculatePlayerRating(
      makePlayer({ position: 'Defender', stats: { redCards: 1, foulsCommitted: 3, goalsConceded: 2 } }),
      { teamGoals: 0, opponentGoals: 2, matchStarted: true },
    )
    const og = calculatePlayerRating(
      makePlayer({ position: 'Defender', stats: { ownGoals: 1, goalsConceded: 2 } }),
      { teamGoals: 0, opponentGoals: 2, matchStarted: true },
    )
    expect(red!).toBeLessThan(6.0)
    expect(og!).toBeLessThan(6.0)
    expect(ratingTier(red!)).toBe('poor')
  })
})
