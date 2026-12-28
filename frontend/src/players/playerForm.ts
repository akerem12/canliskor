// A player's numbers made comparable: per 90 minutes or per match, and only from enough of either. Pure.

import type { PlayerForm, PlayerNumbers } from '../api/types'

export type Measure = 'per90' | 'perMatch' | 'total'
export type Span = 'season' | 'lastTen' | 'lastFive'

export const measures: readonly Measure[] = ['per90', 'perMatch', 'total']

/** So many minutes are needed before a number per 90 says anything: five whole matches in a season, and about two thirds of the latest ones. */
export const minMinutes: Record<Span, number> = { season: 450, lastTen: 300, lastFive: 180 }

/** The same for a number per match. */
export const minMatches = 3

/** Numbers that are a share of something: of the passes, of the duels. The rest are counted. */
const shares = {
  passAccuracy: ({ accuratePasses, passes }) => ratio(accuratePasses, passes),
  duelSuccess: ({ duelsWon, duels }) => ratio(duelsWon, duels),
  cleanSheets: ({ cleanSheets, matches }) => ratio(cleanSheets, matches),
} satisfies Record<string, (numbers: PlayerNumbers) => number | null>

const ratio = (part: number | null, whole: number | null) => (part === null || !whole ? null : (part * 100) / whole)

type Counted = Exclude<keyof PlayerNumbers, 'matches' | 'starts' | 'minutes' | 'cleanSheets' | 'passes' | 'duels' | 'duelsWon'>
export type Figure = Counted | keyof typeof shares

const outfield: readonly Figure[] = [
  'goals', 'assists', 'shots', 'shotsOnTarget', 'keyPasses', 'accuratePasses', 'passAccuracy',
  'tackles', 'interceptions', 'recoveries', 'duelSuccess', 'foulsSuffered', 'foulsCommitted', 'yellowCards',
]
const goalkeeping: readonly Figure[] = ['saves', 'goalsConceded', 'cleanSheets', 'accuratePasses', 'passAccuracy', 'recoveries']

const isKnown = (figure: Figure, numbers: PlayerNumbers) => (figure in shares ? share(figure, numbers) : numbers[figure as Counted]) !== null

/** What there is to say, in display order: only what is known of everybody asked about. */
export const figuresOf = (isGoalkeeper: boolean, ...numbers: PlayerNumbers[]): Figure[] =>
  (isGoalkeeper ? goalkeeping : outfield).filter(figure => numbers.every(some => isKnown(figure, some)))

/** For a player's own table. Some things are only counted for a season: they say nothing about form where there is something to set them against. */
export function figuresOfForm(isGoalkeeper: boolean, form: PlayerForm): Figure[] {
  const latest = spansOf(form).filter(span => span !== 'season')
  return figuresOf(isGoalkeeper, form.season).filter(figure => latest.length === 0 || latest.some(span => isKnown(figure, form[span])))
}

const share = (figure: Figure, numbers: PlayerNumbers) => (figure in shares ? shares[figure as keyof typeof shares](numbers) : null)

export const isEnough = (numbers: PlayerNumbers, measure: Measure, span: Span) =>
  measure === 'total' ? numbers.matches > 0
    : measure === 'perMatch' ? numbers.matches >= minMatches
    : numbers.minutes >= minMinutes[span]

/** Null if it isn't known, or there is too little to go by. */
export function valueOf(numbers: PlayerNumbers, figure: Figure, measure: Measure, span: Span): number | null {
  if (!isEnough(numbers, measure, span)) return null
  // Clean sheets are counted in matches; the other shares are the same however one counts.
  if (figure in shares && !(figure === 'cleanSheets' && measure === 'total')) return share(figure, numbers)
  const count = numbers[figure as Counted | 'cleanSheets']
  if (count === null) return null
  return measure === 'total' ? count : measure === 'perMatch' ? count / numbers.matches : (count * 90) / numbers.minutes
}

/** "0.78", "35.6", "12" and "83%": as exact as makes sense. */
export function formatValue(value: number | null, figure: Figure, measure: Measure, locale: string): string {
  if (value === null) return '–'
  if (figure in shares && !(figure === 'cleanSheets' && measure === 'total')) {
    return (value / 100).toLocaleString(locale, { style: 'percent', maximumFractionDigits: 0 })
  }
  const digits = measure === 'total' ? 0 : value < 10 ? 2 : 1
  return value.toLocaleString(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits })
}

/** The stretches worth a column: the latest ten say nothing new where there have only been nine. */
export const spansOf = (form: PlayerForm): Span[] => [
  'season',
  ...(form.season.matches > 10 ? ['lastTen' as const] : []),
  ...(form.matches.length > 5 ? ['lastFive' as const] : []),
]

const lessIsBetter: ReadonlySet<Figure> = new Set<Figure>(['goalsConceded', 'foulsCommitted', 'yellowCards'])

/** Which of two players does better in something: 0 or 1; null if neither does or it can't be told. */
export function betterOf(figure: Figure, first: number | null, second: number | null): 0 | 1 | null {
  if (first === null || second === null || first === second) return null
  return first > second !== lessIsBetter.has(figure) ? 0 : 1
}
