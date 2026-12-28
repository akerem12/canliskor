import type { Match } from './api/types'

/** A match minute and what is added to it: "45'+2'" is 45 and 2. Null for anything that isn't a minute. */
export function parseClock(clock: string | null): { minute: number; added: number } | null {
  const found = /^(\d{1,3})'?(?:\s*\+\s*(\d{1,2}))?/.exec(clock ?? '')
  return found ? { minute: Number(found[1]), added: Number(found[2] ?? 0) } : null
}

/** One half on the axis. */
interface Part {
  /** The last minute before it: 0, 45, 90, 105. */
  after: number
  /** Where it begins on the axis, in minutes. */
  from: number
  /** With the time added to it, as far as something is known to have happened in it. */
  length: number
}

/**
 * The minutes of a match in a row, stoppage time in its place: the 46th minute comes after 45+3, not before it. A match
 * has two halves from the start; extra time only once it is known to be played.
 */
export interface MatchAxis {
  length: number
  /** The end of a minute on the axis: 1 for the first. Null if it isn't a minute. */
  at: (clock: string | null) => number | null
  /** The other way round: the clock at the end of this minute of the axis. */
  clockAt: (at: number) => string
  ticks: { at: number; label: string }[]
}

const starts = [0, 45, 90, 105]

export function matchAxis(clocks: readonly (string | null)[]): MatchAxis {
  const known = clocks.map(parseClock).filter(clock => clock !== null)
  const partOf = ({ minute, added }: { minute: number; added: number }) => {
    // The last minute of a half belongs to it with and without added time.
    const part = starts.findLastIndex(after => minute > after)
    return { part: Math.max(0, part), into: minute - starts[Math.max(0, part)] + added }
  }

  const count = Math.max(2, ...known.map(clock => partOf(clock).part + 1))
  const parts: Part[] = []
  for (const [i, after] of starts.slice(0, count).entries()) {
    const regular = i < 2 ? 45 : 15
    const previous = parts[i - 1]
    parts.push({
      after,
      from: previous ? previous.from + previous.length : 0,
      length: Math.max(regular, ...known.map(partOf).filter(clock => clock.part === i).map(clock => clock.into)),
    })
  }

  const last = parts[parts.length - 1]
  const end = last.after + (count > 2 ? 15 : 45)
  return {
    length: last.from + last.length,
    at: clock => {
      const parsed = parseClock(clock)
      if (!parsed) return null
      const { part, into } = partOf(parsed)
      const own = parts[Math.min(part, parts.length - 1)]
      return own.from + Math.min(into, own.length)
    },
    clockAt: at => {
      const part = parts.findLast(({ from }) => at > from) ?? parts[0]
      const regular = part.after < 90 ? 45 : 15
      const into = at - part.from
      return into > regular ? `${part.after + regular}'+${into - regular}'` : `${part.after + into}'`
    },
    ticks: [
      { at: 0, label: "0'" },
      { at: parts[1].from, label: "45'" },
      ...(count > 2 ? [{ at: parts[2].from, label: "90'" }] : []),
      { at: last.from + (count > 2 ? 15 : 45), label: `${end}'` },
    ],
  }
}

/** Up to where a match has got, as a clock. Null before it and if it isn't said. */
export function clockOf(match: Pick<Match, 'status' | 'clock'>): string | null {
  if (match.status === 'HalfTime') return "45'"
  // Just kicked off, and no clock yet: nothing has been played.
  return match.status === 'Live' ? match.clock ?? "0'" : null
}
