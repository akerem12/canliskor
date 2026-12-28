import type { Match } from './api/types'
import type { Dictionary } from './i18n/en'

const TimeZone = 'Europe/Istanbul'

const timeFormat = new Intl.DateTimeFormat('en-GB', { timeZone: TimeZone, hour: '2-digit', minute: '2-digit' })
// en-CA formats dates as YYYY-MM-DD, the same shape the API uses.
const dateFormat = new Intl.DateTimeFormat('en-CA', { timeZone: TimeZone, year: 'numeric', month: '2-digit', day: '2-digit' })

/** Formatters are costly to build, so each locale's set is built once. */
const formats = new Map<string, Record<'long' | 'short' | 'date' | 'weekdayDate' | 'numeric' | 'weekday' | 'dayMonth', Intl.DateTimeFormat>>()

function formatsFor(locale: string) {
  let entry = formats.get(locale)
  if (!entry) {
    entry = {
      long: new Intl.DateTimeFormat(locale, { timeZone: TimeZone, weekday: 'long', day: 'numeric', month: 'long' }),
      short: new Intl.DateTimeFormat(locale, { timeZone: TimeZone, weekday: 'short', day: 'numeric', month: 'short' }),
      date: new Intl.DateTimeFormat(locale, { timeZone: TimeZone, day: 'numeric', month: 'short', year: 'numeric' }),
      weekdayDate: new Intl.DateTimeFormat(locale, { timeZone: TimeZone, weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }),
      numeric: new Intl.DateTimeFormat(locale, { timeZone: TimeZone, day: '2-digit', month: '2-digit', year: '2-digit' }),
      weekday: new Intl.DateTimeFormat(locale, { timeZone: TimeZone, weekday: 'short' }),
      dayMonth: new Intl.DateTimeFormat(locale, { timeZone: TimeZone, day: 'numeric', month: 'short' }),
    }
    formats.set(locale, entry)
  }
  return entry
}

function parseDate(value: string): Date | null {
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? null : date
}

/** "20:00" in Istanbul, whatever the viewer's own time zone is. The same in every language. */
export const formatTime = (iso: string) => {
  const date = parseDate(iso)
  return date ? timeFormat.format(date) : ''
}

/** False if only the match's day is known: the hour in its kick-off then only fills the gap. */
export const isTimeSet = (match: Pick<Match, 'isTimeSet'>) => match.isTimeSet !== false

/** When a match starts, or that nobody knows yet. */
export const formatKickoff = (match: Pick<Match, 'kickoff' | 'isTimeSet'>, t: Dictionary) =>
  isTimeSet(match) ? formatTime(match.kickoff) : t.status.timeOpen

/** Today's date in Istanbul as YYYY-MM-DD — the backend's definition of "today". */
export const istanbulToday = (now = new Date()) => dateFormat.format(now)

/** The hour of the day in Istanbul, 0 to 23. */
export const istanbulHour = (now = new Date()) => Number(timeFormat.format(now).slice(0, 2)) % 24

/** "Friday 9 October", or "9 Ekim Cuma" in Turkish. */
export const formatLongDate = (yyyyMmDd: string, t: Dictionary) => {
  const date = parseDate(`${yyyyMmDd}T12:00:00+03:00`)
  return date ? formatsFor(t.locale).long.format(date) : yyyyMmDd
}

/** Calendar arithmetic on YYYY-MM-DD strings (done in UTC, so no time zone or DST can shift the day). */
export function addDays(yyyyMmDd: string, days: number): string {
  const date = parseDate(`${yyyyMmDd}T00:00:00Z`)
  if (!date) return yyyyMmDd
  date.setUTCDate(date.getUTCDate() + days)
  return date.toISOString().slice(0, 10)
}

/** "Today", "Tomorrow", or e.g. "Sat 10 Oct". */
export function formatDayLabel(yyyyMmDd: string, offset: number, t: Dictionary): string {
  const relative: Record<number, string> = { [-1]: t.days.yesterday, 0: t.days.today, 1: t.days.tomorrow }
  if (relative[offset]) return relative[offset]
  const date = parseDate(`${yyyyMmDd}T12:00:00+03:00`)
  return date ? formatsFor(t.locale).short.format(date) : yyyyMmDd
}

/** Two-line calendar tile label: `{ top: "Today", bottom: "19 Dec" }` or `{ top: "Sat", bottom: "20 Dec" }`. */
export function formatDayParts(yyyyMmDd: string, offset: number, t: Dictionary): { top: string; bottom: string } {
  const relative: Record<number, string> = { [-1]: t.days.yesterday, 0: t.days.today, 1: t.days.tomorrow }
  const date = parseDate(`${yyyyMmDd}T12:00:00+03:00`)
  if (!date) return { top: relative[offset] ?? '', bottom: yyyyMmDd }
  const fmt = formatsFor(t.locale)
  return {
    top: relative[offset] ?? fmt.weekday.format(date),
    bottom: fmt.dayMonth.format(date),
  }
}

/** "Sat 10 Oct" in Istanbul, for a match's kickoff. */
export const formatMatchDate = (iso: string, t: Dictionary) => {
  const date = parseDate(iso)
  return date ? formatsFor(t.locale).short.format(date) : ''
}

/** "21.10.26" (Turkish) or "21/10/26" (English) in Istanbul: a match's day in little room. */
export const formatNumericDate = (iso: string, t: Dictionary) => {
  const date = parseDate(iso)
  return date ? formatsFor(t.locale).numeric.format(date) : ''
}

/** "31 Jan 2026" in Istanbul: a date that may be years back. */
export const formatDate = (iso: string, t: Dictionary) => {
  const date = parseDate(iso)
  return date ? formatsFor(t.locale).date.format(date) : ''
}

/** "Saturday 10 October 2026" in Istanbul. */
export const formatDateWithWeekday = (iso: string, t: Dictionary) => {
  const date = parseDate(iso)
  return date ? formatsFor(t.locale).weekdayDate.format(date) : ''
}
