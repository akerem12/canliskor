import { getDay } from '../api/http'
import type { MatchDay } from '../api/types'

let early: Promise<MatchDay> | null = null

/** Asks for today's matches before anything is drawn. On a slow phone that takes longer than the answer does. */
export function askForToday() {
  early = getDay()
  early.catch(() => {})
}

/** Like getDay; the first time somebody wants today, the answer may be on its way already. */
export function getDayOnce(date: string | undefined, signal: AbortSignal): Promise<MatchDay> {
  const waiting = date === undefined ? early : null
  early = null
  return waiting ?? getDay(date, signal)
}
