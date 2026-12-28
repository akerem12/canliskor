import type { MatchAction, MatchAnalysis, Side } from './api/types'
import type { MatchAxis } from './matchClock'
import { matchAxis } from './matchClock'

export const isShot = (action: MatchAction) => action.type !== 'Corner'
export const isOnTarget = (action: MatchAction) => action.type === 'Goal' || action.type === 'ShotOnTarget'

export interface GoalsExpected {
  axis: MatchAxis
  /** One point a shot, in match order, with the side's total after it. */
  home: ExpectedPoint[]
  away: ExpectedPoint[]
  total: { home: number; away: number }
  /** Shots the source gives no value for. They are in no total. */
  missing: number
  /** Where the lines end. */
  end: number
}

export interface ExpectedPoint {
  at: number
  total: number
  action: MatchAction
}

/** Both sides' expected goals adding up shot by shot. Null if no shot has a value. */
export function goalsExpected(analysis: MatchAnalysis, until: string | null): GoalsExpected | null {
  const shots = analysis.actions.filter(isShot)
  const valued = shots.filter(shot => shot.expectedGoals !== null)
  if (valued.length === 0) return null

  const axis = matchAxis([...analysis.actions.map(action => action.clock), until])
  const line = (side: Side) => {
    let total = 0
    return valued.filter(shot => shot.side === side).flatMap(action => {
      const at = axis.at(action.clock)
      total += action.expectedGoals ?? 0
      return at === null ? [] : [{ at, total, action }]
    })
  }
  const [home, away] = [line('Home'), line('Away')]
  const last = Math.max(0, ...home.map(point => point.at), ...away.map(point => point.at))
  return {
    axis,
    home,
    away,
    total: { home: home.at(-1)?.total ?? 0, away: away.at(-1)?.total ?? 0 },
    missing: shots.length - valued.length,
    end: Math.max(last, (until === null ? null : axis.at(until)) ?? axis.length),
  }
}

/** A side's total at a place on the axis. */
export const expectedAt = (line: readonly ExpectedPoint[], at: number) => line.findLast(point => point.at <= at)?.total ?? 0

/** The line as an SVG path in a box 100 by 100: level until the next shot. */
export function stepPath(line: readonly ExpectedPoint[], { axis, end }: GoalsExpected, top: number): string {
  const x = (at: number) => round((at / axis.length) * 100)
  const y = (total: number) => round(100 - (total / top) * 100)
  return `M0 100${line.map(point => `H${x(point.at)}V${y(point.total)}`).join('')}H${x(end)}`
}

const round = (value: number) => Math.round(value * 100) / 100

/**
 * The pitch as the source divides it: from 0 to 100 both ways with the lines always at the same figures, whatever the
 * size of the real one. Drawn 68 wide and 105 long, with the goal at the top.
 */
export const Pitch = { width: 68, length: 105 }

export interface PlacedShot {
  action: MatchAction
  /** From the left, seen by the attacking team. */
  x: number
  /** From the goal line. */
  y: number
}

/** A side's shots that have a place, the latest last. */
export const placedShots = (actions: readonly MatchAction[], side: Side): PlacedShot[] =>
  actions.flatMap(action => action.side === side && isShot(action) && action.x !== null && action.y !== null
    ? [{ action, x: round(((100 - action.y) / 100) * Pitch.width), y: round(((100 - action.x) / 100) * Pitch.length) }]
    : [])

/** How much of the pitch is needed to show them all: a third of it at least. */
export const depthOf = (shots: readonly PlacedShot[]) => Math.min(Pitch.length, Math.max(36, ...shots.map(shot => Math.ceil(shot.y) + 3)))

/** The shot nearest to a place, if it is near enough to be meant. */
export function nearestShot(shots: readonly PlacedShot[], x: number, y: number, within: number): PlacedShot | null {
  let best: PlacedShot | null = null
  let distance = within
  for (const shot of shots) {
    const its = Math.hypot(shot.x - x, shot.y - y)
    if (its <= distance) [best, distance] = [shot, its]
  }
  return best
}
