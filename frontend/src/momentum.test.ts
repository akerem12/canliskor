import { describe, expect, it } from 'vitest'
import type { MatchEvent, MatchMomentum, MomentumAction, MomentumHalf } from './api/types'
import { momentumChart, nearestMinute, onTop, shareOnTop } from './momentum'

const half = (after: number, home: (number | null)[], away: (number | null)[] = home.map(value => (value === null ? null : 0))): MomentumHalf =>
  ({ after, regular: after < 90 ? 45 : 15, home, away })
const values = (count: number, value: number | null = 0) => Array.from({ length: count }, () => value)
const momentum = (halves: MomentumHalf[], actions: MomentumAction[] = []): MatchMomentum => ({ version: '1', source: 'Commentary', halves, actions, hasPossession: false })
const action = (type: MomentumAction['type'], side: MomentumAction['side'], clock: string): MomentumAction => ({ type, side, clock, player: null, isPenalty: false })
const event = (type: MatchEvent['type'], side: MatchEvent['side'], clock: string): MatchEvent => ({ type, side, clock, player: 'X', relatedPlayer: null, playerId: null, relatedPlayerId: null })

describe('momentumChart', () => {
  it('has the whole match in view from the start, with a break between the halves', () => {
    const chart = momentumChart(momentum([half(0, [0, 3, 2.4], [0, 0, 1])]), [])
    expect(chart.length).toBe(45 + 3 + 45)
    expect(chart.minutes.map(({ x, clock, net }) => [x, clock, net])).toEqual([[0, "1'", 0], [1, "2'", 3], [2, "3'", 1.4]])
    expect(chart.ticks.map(tick => tick.label)).toEqual(["0'", "15'", "30'", "45'", "60'", "75'", "90'"])
    expect(chart.breaks).toEqual([46.5])
  })

  it('puts added time in its place and extra time at the end', () => {
    const chart = momentumChart(momentum([half(0, values(48)), half(45, values(50)), half(90, values(15)), half(105, values(16))]), [])
    expect(chart.minutes[47].clock).toBe("45'+3'")
    expect(chart.minutes[48]).toMatchObject({ x: 51, clock: "46'" })
    expect(chart.minutes.at(-1)?.clock).toBe("120'+1'")
    expect(chart.length).toBe(48 + 50 + 15 + 16 + 3 * 3)
    expect(chart.ticks.slice(-3).map(tick => tick.label)).toEqual(["90'", "105'", "120'"])
  })

  it('knows what makes up a minute, but not across the break', () => {
    const chart = momentumChart(momentum(
      [half(0, values(47)), half(45, values(3))],
      [action('Corner', 'Home', "40'"), action('ShotOnTarget', 'Away', "44'"), action('Corner', 'Away', "45'+1'"), action('OtherShot', 'Home', "47'")]), [])
    const because = (clock: string) => chart.minutes.find(minute => minute.clock === clock)!.because.map(({ clock: its }) => its)
    expect(because("44'")).toEqual(["44'", "40'"])
    expect(because("45'")).toEqual(["44'"])
    expect(because("45'+2'")).toEqual(["45'+1'", "44'"])
    expect(because("46'")).toEqual([])
    expect(because("48'")).toEqual(["47'"])
  })

  it('marks goals and red cards at their minute', () => {
    const chart = momentumChart(momentum([half(0, values(46)), half(45, values(45))]), [
      event('OwnGoal', 'Away', "45'+1'"), event('YellowCard', 'Home', "50'"), event('RedCard', 'Home', "90'"), event('Substitution', 'Home', "60'"),
    ])
    expect(chart.minutes.filter(minute => minute.marks.length > 0).map(({ clock, marks }) => [clock, marks[0].side, marks[0].kind])).toEqual([["45'+1'", 'Away', 'goal'], ["90'", 'Home', 'red']])
  })

  it('tells the stretches nobody saw from quiet ones', () => {
    const chart = momentumChart(momentum([half(0, [0, null, null, 2, null])]), [])
    expect(chart.unseen).toEqual([{ from: 1, to: 3 }, { from: 4, to: 5 }])
    expect(chart.minutes[1].net).toBeNull()
  })

  it('leaves a quiet match looking quiet', () => {
    expect(momentumChart(momentum([half(0, [1, 0.5])]), []).peak).toBe(6)
    expect(momentumChart(momentum([half(0, [1], [9])]), []).peak).toBe(8)
  })
})

it('finds the minute that is meant, also beyond the last one', () => {
  const chart = momentumChart(momentum([half(0, values(45)), half(45, values(2))]), [])
  expect(nearestMinute(chart, 0)?.clock).toBe("1'")
  expect(nearestMinute(chart, 10.2 / chart.length)?.clock).toBe("11'")
  expect(nearestMinute(chart, 1)?.clock).toBe("47'")
  expect(nearestMinute(momentumChart(momentum([half(0, [])]), []), 0.5)).toBeUndefined()
})

it('says who was on top how often, once there is enough to say', () => {
  const chart = momentumChart(momentum([half(0, [...values(4, 2), ...values(4, 0.3), ...values(2, 0), ...values(5, null)], [...values(8), ...values(2, 3), ...values(5, null)])]), [])
  expect(chart.minutes.slice(0, 9).map(onTop)).toEqual(['Home', 'Home', 'Home', 'Home', null, null, null, null, 'Away'])
  expect(shareOnTop(chart)).toEqual({ home: 40, away: 20 })
  expect(shareOnTop(momentumChart(momentum([half(0, values(9, 2))]), []))).toBeNull()
})
