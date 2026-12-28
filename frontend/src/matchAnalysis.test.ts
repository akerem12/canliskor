import { describe, expect, it } from 'vitest'
import type { MatchAction, MatchAnalysis } from './api/types'
import { depthOf, expectedAt, goalsExpected, nearestShot, placedShots, stepPath } from './matchAnalysis'

const action = (type: MatchAction['type'], side: MatchAction['side'], clock: string, more: Partial<MatchAction> = {}): MatchAction => ({
  type, side, clock, player: null, playerId: null, x: null, y: null, isPenalty: false, expectedGoals: null, ...more,
})
const written = (...actions: MatchAction[]): MatchAnalysis => ({ source: 'Commentary', actions, seen: [], lastUpdatedUtc: '' })

describe('goalsExpected', () => {
  const analysis = written(
    action('ShotOnTarget', 'Home', "10'", { expectedGoals: 0.2 }),
    action('ShotBlocked', 'Away', "12'", { expectedGoals: 0.05 }),
    action('Corner', 'Away', "13'"),
    action('Goal', 'Home', "45'+1'", { expectedGoals: 0.5 }),
    action('ShotOffTarget', 'Away', "50'"),
  )

  it('adds up shot by shot and says what is missing', () => {
    const expected = goalsExpected(analysis, "60'")!
    expect(expected.home.map(point => [point.at, point.total])).toEqual([[10, 0.2], [46, 0.7]])
    expect(expected.total).toEqual({ home: 0.7, away: 0.05 })
    expect(expected.missing).toBe(1)
    expect(expected.end).toBe(61)
    expect([5, 10, 45, 46, 90].map(at => expectedAt(expected.home, at))).toEqual([0, 0.2, 0.2, 0.7, 0.7])
  })

  it('stays level between two shots', () => {
    const expected = goalsExpected(written(action('ShotOnTarget', 'Home', "45'", { expectedGoals: 0.5 })), null)!
    expect(stepPath(expected.home, expected, 1)).toBe('M0 100H50V50H100')
    expect(stepPath(expected.away, expected, 1)).toBe('M0 100H100')
  })

  it('is not there without a single value', () => {
    expect(goalsExpected(written(action('ShotOnTarget', 'Home', "10'")), null)).toBeNull()
  })
})

describe('the shot map', () => {
  it('has the goal at the top and the left of the attacking team on the left', () => {
    const [penalty, corner] = placedShots([
      action('Goal', 'Home', "5'", { x: 88.5, y: 50 }), action('ShotOffTarget', 'Home', "6'", { x: 100, y: 100 }),
      action('Goal', 'Away', "7'", { x: 90, y: 40 }), action('ShotOffTarget', 'Home', "8'"), action('Corner', 'Home', "9'", { x: 100, y: 0 }),
    ], 'Home')
    // Eleven metres are a little more on a pitch of another length: the source measures in hundredths.
    expect(penalty.x).toBe(34)
    expect(penalty.y).toBeCloseTo(12.08)
    expect(corner).toMatchObject({ x: 0, y: 0 })
    expect(placedShots([action('ShotOffTarget', 'Home', "8'")], 'Home')).toEqual([])
  })

  it('shows as much of the pitch as it takes', () => {
    const at = (x: number) => placedShots([action('Goal', 'Home', "5'", { x, y: 50 })], 'Home')
    expect(depthOf([])).toBe(36)
    expect(depthOf(at(88.5))).toBe(36)
    expect(depthOf(at(50))).toBe(56)
    expect(depthOf(at(0))).toBe(105)
  })

  it('picks the shot that is meant', () => {
    const shots = placedShots([action('Goal', 'Home', "5'", { x: 90, y: 50 }), action('ShotBlocked', 'Home', "6'", { x: 80, y: 50 })], 'Home')
    expect(nearestShot(shots, 34, 12, 5)?.action.type).toBe('Goal')
    expect(nearestShot(shots, 34, 19, 5)?.action.type).toBe('ShotBlocked')
    expect(nearestShot(shots, 5, 5, 5)).toBeNull()
  })
})
