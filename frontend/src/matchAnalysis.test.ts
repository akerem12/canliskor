import { describe, expect, it } from 'vitest'
import type { MatchAction, MatchAnalysis, MatchEvent } from './api/types'
import { depthOf, expectedAt, goalsExpected, minuteAt, nearestShot, placedShots, pressure, pressureOf, stepPath } from './matchAnalysis'

const action = (type: MatchAction['type'], side: MatchAction['side'], clock: string, more: Partial<MatchAction> = {}): MatchAction => ({
  type, side, clock, player: null, playerId: null, x: null, y: null, isPenalty: false, expectedGoals: null, ...more,
})
const written = (...actions: MatchAction[]): MatchAnalysis => ({ source: 'Commentary', actions, seen: [], lastUpdatedUtc: '' })
const counted = (seen: MatchAnalysis['seen'], ...actions: MatchAction[]): MatchAnalysis => ({ source: 'Observed', actions, seen, lastUpdatedUtc: '' })
const goal = (side: MatchEvent['side'], clock: string): MatchEvent => ({ type: 'Goal', side, clock, player: null, relatedPlayer: null, playerId: null, relatedPlayerId: null })

describe('pressure', () => {
  it('weighs what happened as the page says', () => {
    expect((['Goal', 'ShotOnTarget', 'ShotOnWoodwork', 'ShotOffTarget', 'ShotBlocked', 'OtherShot', 'Corner'] as const).map(type => pressureOf(action(type, 'Home', "1'"))))
      .toEqual([3, 3, 3, 2, 2, 2, 1])
  })

  it('fades over five minutes and adds up', () => {
    const { minutes } = pressure(written(action('ShotOnTarget', 'Home', "10'"), action('Corner', 'Home', "12'"), action('ShotBlocked', 'Away', "10'")), [], null)
    expect(minutes[8]).toMatchObject({ at: 9, home: 0, away: 0 })
    expect(minutes[9].home).toBeCloseTo(3)
    expect(minutes[9].away).toBeCloseTo(2)
    expect(minutes[11].home).toBeCloseTo(3 * 0.6 + 1)
    expect(minutes[13].home).toBeCloseTo(3 * 0.2 + 0.6)
    expect(minutes[14].home).toBeCloseTo(0.4)
    expect(minutes[16].home).toBe(0)
  })

  it('goes as far as the match has got', () => {
    expect(pressure(written(action('Corner', 'Home', "3'")), [], "20'").minutes).toHaveLength(20)
    expect(pressure(written(action('Corner', 'Home', "3'")), [], null).minutes).toHaveLength(90)
    // The clock stands at 45 during the break, whatever was added.
    expect(pressure(written(action('Corner', 'Home', "45'+2'")), [], "45'").minutes).toHaveLength(47)
  })

  it('knows nothing about the minutes nobody saw', () => {
    const { minutes } = pressure(counted([{ from: "20'", to: "45'" }, { from: "46'", to: "60'" }], action('ShotOnTarget', 'Home', "21'")), [], "60'")
    expect(minutes.filter(minute => !minute.seen).map(minute => minute.at)).toEqual(Array.from({ length: 19 }, (_, i) => i + 1))
    expect(minutes[20].home).toBeCloseTo(3)
  })

  it('ends with what was seen last if that is hardly behind the clock', () => {
    const watched = counted([{ from: "1'", to: "39'" }], action('Corner', 'Home', "3'"))
    expect(pressure(watched, [], "40'").minutes).toHaveLength(39)
    expect(pressure(watched, [], "44'").minutes.filter(minute => !minute.seen).map(minute => minute.at)).toEqual([40, 41, 42, 43, 44])
  })

  it('marks the goals and finds the minute that is pointed at', () => {
    const chart = pressure(written(action('Corner', 'Home', "3'")), [goal('Away', "45'+1'")], null)
    expect(chart.goals).toEqual([{ at: 46, event: goal('Away', "45'+1'") }])
    expect(minuteAt(chart, 0)?.at).toBe(1)
    expect(minuteAt(chart, 2.5 / 91)).toMatchObject({ at: 3, actions: [{ type: 'Corner' }] })
    expect(minuteAt(chart, 1)?.at).toBe(91)
  })
})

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
