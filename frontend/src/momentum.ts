import type { MatchEvent, MatchMomentum, MomentumAction, Side } from './api/types'
import { parseClock } from './matchClock'
import { isGoal } from './matchEvents'

/** Minutes until an action no longer counts, as the server reckons (AttackMomentum). */
export const FadesIn = 5

/** Between two halves, in minutes on the axis. */
const Break = 3

/** A difference as small as this is drawn as small as it is, instead of filling a quiet match's chart. */
const LowestPeak = 6

/** Below this neither side is said to be on top. */
const Balanced = 0.5

export interface MomentumMark {
  side: Side
  kind: 'goal' | 'red'
  event: MatchEvent
}

export interface MomentumMinute {
  /** The left edge of its bar on the axis, which is as wide as one. */
  x: number
  clock: string
  /** The home side's value less the away side's. Null if nothing is known about this minute. */
  net: number | null
  /** What makes up the value: the actions of the last five minutes, the latest first. */
  because: MomentumAction[]
  marks: MomentumMark[]
}

export interface MomentumChart {
  minutes: MomentumMinute[]
  /** Of the whole axis, breaks included. */
  length: number
  peak: number
  ticks: { x: number; label: string }[]
  /** The middle of each break. */
  breaks: number[]
  /** Stretches nobody saw. */
  unseen: { from: number; to: number }[]
}

/** Lays the minutes out in a row: added time in its place, a break between two halves, and the second half from the start. */
export function momentumChart(momentum: MatchMomentum, events: readonly MatchEvent[]): MomentumChart {
  const minutes: MomentumMinute[] = []
  const ticks = [{ x: 0, label: "0'" }]
  const breaks: number[] = []
  let x = 0

  const inHalf = (clock: string, after: number) => {
    const parsed = parseClock(clock)
    // The last minute of a half belongs to it with and without added time.
    const its = parsed && [105, 90, 45, 0].find(start => parsed.minute > start || start === 0)
    return parsed && its === after ? parsed.minute - after + parsed.added : null
  }

  const halves = momentum.halves.length > 1 ? momentum.halves : [...momentum.halves, { after: 45, regular: 45, home: [], away: [] }]
  for (const [i, { after, regular, home, away }] of halves.entries()) {
    if (i > 0) {
      breaks.push(x + Break / 2)
      x += Break
    }
    const actions = momentum.actions.map(action => ({ action, into: inHalf(action.clock, after) })).filter(entry => entry.into !== null)
    const marks = events.flatMap(event => {
      const into = inHalf(event.clock, after)
      const kind = isGoal(event) ? 'goal' : event.type === 'RedCard' ? 'red' : null
      return into !== null && kind ? [{ into, mark: { side: event.side, kind, event } satisfies MomentumMark }] : []
    })

    for (const [index, ours] of home.entries()) {
      const into = index + 1
      const theirs = away[index]
      minutes.push({
        x: x + index,
        clock: into > regular ? `${after + regular}'+${into - regular}'` : `${after + into}'`,
        net: ours === null || theirs === null ? null : Math.round((ours - theirs) * 100) / 100,
        because: actions.filter(entry => entry.into! <= into && entry.into! > into - FadesIn).map(entry => entry.action).reverse(),
        marks: marks.filter(entry => entry.into === into).map(entry => entry.mark),
      })
    }

    for (let minute = 15; minute <= regular; minute += 15) ticks.push({ x: x + minute, label: `${after + minute}'` })
    x += Math.max(regular, home.length)
  }

  return {
    minutes,
    length: x,
    peak: Math.max(LowestPeak, ...minutes.map(minute => Math.abs(minute.net ?? 0))),
    ticks,
    breaks,
    unseen: minutes.reduce<{ from: number; to: number }[]>((spans, minute) => {
      if (minute.net !== null) return spans
      const last = spans.at(-1)
      if (last?.to === minute.x) last.to = minute.x + 1
      else spans.push({ from: minute.x, to: minute.x + 1 })
      return spans
    }, []),
  }
}

/** The minute whose bar is nearest to a place, 0 to 1 from left to right. */
export function nearestMinute({ minutes, length }: MomentumChart, place: number): MomentumMinute | undefined {
  const wanted = place * length - 0.5
  return minutes.reduce<MomentumMinute | undefined>((best, minute) => (best && Math.abs(best.x - wanted) <= Math.abs(minute.x - wanted) ? best : minute), undefined)
}

/** Who was on top in a minute; null if nobody was, or it isn't known. */
export const onTop = ({ net }: MomentumMinute): Side | null => (net === null || Math.abs(net) < Balanced ? null : net > 0 ? 'Home' : 'Away')

/** The share of the minutes known in which each side was on top, in percent. Null as long as there are too few to say. */
export function shareOnTop({ minutes }: MomentumChart): { home: number; away: number } | null {
  const known = minutes.filter(minute => minute.net !== null)
  if (known.length < 10) return null
  const of = (side: Side) => Math.round((known.filter(minute => onTop(minute) === side).length / known.length) * 100)
  return { home: of('Home'), away: of('Away') }
}
