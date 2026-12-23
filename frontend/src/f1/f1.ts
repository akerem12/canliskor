import type { Dictionary } from '../i18n/en'
import { formatDate, formatMatchDate, formatTime } from '../time'
import type { F1Driver, F1Race, F1Result } from './types'

/** The constructors' championship is eight years younger than the drivers'. */
export const FirstConstructorsSeason = 1958

export const driverName = (driver: F1Driver) => `${driver.givenName} ${driver.familyName}`.trim()

/** The race in progress or the first one still to come; null once the season is over. */
export const nextRace = (races: readonly F1Race[]) => races.find(race => race.status !== 'Finished') ?? null

/** Points are halves and even smaller shares in some old seasons: "0.14", in Turkish "0,14". */
export const formatPoints = (points: number, t: Dictionary) => points.toLocaleString(t.locale)

/** Whether an old constructor's picture is a photo (of a car, or of a badge) or a drawn logo on black, not one to blend into the page. */
export const isPhoto = (url: string) => /\.jpe?g$/i.test(url) ? !/logo/i.test(url) : /UOP_Shadow/.test(url)

/** "GB" → "United Kingdom", "Birleşik Krallık". */
export function countryName(code: string, t: Dictionary): string | undefined {
  try {
    return new Intl.DisplayNames(t.locale, { type: 'region' }).of(code)
  } catch {
    return undefined
  }
}

/** "Sun 8 Mar, 07:00" in Istanbul, or with the year ("13 May 1950") when only the day is known. */
export const formatStart = ({ date, start }: { date: string; start: string | null }, t: Dictionary) =>
  start ? `${formatMatchDate(start, t)}, ${formatTime(start)}` : formatDate(`${date}T12:00:00+03:00`, t)

/** The last column of a result: the time or gap, how many laps down, or why there is neither. */
export function resultText(result: F1Result, t: Dictionary): string {
  if (result.outcome !== 'Classified') {
    const outcome = t.f1.outcomes[result.outcome]
    return result.reason ? `${outcome} · ${result.reason}` : outcome
  }
  if (result.time) return result.time
  return result.lapsBehind ? t.f1.lapsBehind(result.lapsBehind) : '–'
}
