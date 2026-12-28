import type { MatchAction, MatchAnalysis, MatchEvent, Side } from './api/types'
import type { MatchAxis } from './matchClock'
import { matchAxis } from './matchClock'
import { isGoal } from './matchEvents'

export const isShot = (action: MatchAction) => action.type !== 'Corner'
export const isOnTarget = (action: MatchAction) => action.type === 'Goal' || action.type === 'ShotOnTarget'

/** What an action adds to its team's pressure. The page says so next to the chart; nothing else goes into it. */
export function pressureOf(action: MatchAction): number {
  if (action.type === 'Corner') return 1
  return isOnTarget(action) || action.type === 'ShotOnWoodwork' ? 3 : 2
}

/** Minutes until an action no longer counts. It loses the same part of its weight with each. */
export const PressureFades = 5

export interface PressureMinute {
  /** The end of the minute on the axis. */
  at: number
  home: number
  away: number
  /** False if nobody was looking then: nothing is known about it, which isn't the same as nothing having happened. */
  seen: boolean
  /** What happened in this very minute. */
  actions: MatchAction[]
}

export interface Pressure {
  axis: MatchAxis
  minutes: PressureMinute[]
  /** The highest value of either side, at least that of one shot on target. */
  peak: number
  goals: { at: number; event: MatchEvent }[]
}

/**
 * How much each side pressed, minute by minute: the shots and corners of the last five minutes, the latest counting most.
 * @param until The clock the match has got to; null if it is over.
 */
export function pressure(analysis: MatchAnalysis, events: readonly MatchEvent[], until: string | null): Pressure {
  const goals = events.filter(isGoal)
  const spans = analysis.source === 'Observed' ? analysis.seen : null
  const axis = matchAxis([
    ...analysis.actions.map(action => action.clock), ...events.map(event => event.clock), until, ...(spans ?? []).flatMap(span => [span.from, span.to]),
  ])
  const placed = analysis.actions.map(action => ({ action, at: axis.at(action.clock) })).filter((entry): entry is { action: MatchAction; at: number } => entry.at !== null)
  const seen = spans?.map(({ from, to }) => ({ from: axis.at(from) ?? 0, to: axis.at(to) ?? 0 }))
  // At the break the clock says 45, whatever was added.
  const now = until === null ? null : axis.at(until)
  const lastSeen = seen?.at(-1)?.to
  // What the server saw is a little behind the clock on the page; that isn't a gap yet.
  const isBehind = now !== null && lastSeen !== undefined && lastSeen < now && now - lastSeen <= 2
  const end = now === null ? axis.length : Math.max(isBehind ? lastSeen : now, ...placed.map(entry => entry.at))

  const minutes: PressureMinute[] = []
  for (let at = 1; at <= end; at++) {
    const value = (side: Side) => placed.reduce((sum, { action, at: happened }) => {
      const age = at - happened
      return action.side === side && age >= 0 && age < PressureFades ? sum + pressureOf(action) * (1 - age / PressureFades) : sum
    }, 0)
    const isSeen = seen?.some(({ from, to }) => at >= from && at <= to) ?? true
    minutes.push({
      at,
      home: isSeen ? value('Home') : 0,
      away: isSeen ? value('Away') : 0,
      seen: isSeen,
      actions: placed.filter(entry => entry.at === at).map(entry => entry.action),
    })
  }

  return {
    axis,
    minutes,
    peak: Math.max(3, ...minutes.flatMap(({ home, away }) => [home, away])),
    goals: goals.map(event => ({ at: axis.at(event.clock), event })).filter((goal): goal is { at: number; event: MatchEvent } => goal.at !== null),
  }
}

/** The minute whose bar is at this place, 0 to 1 from left to right. */
export const minuteAt = ({ minutes, axis }: Pressure, place: number): PressureMinute | undefined =>
  minutes[Math.min(minutes.length - 1, Math.max(0, Math.ceil(place * axis.length) - 1))]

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
