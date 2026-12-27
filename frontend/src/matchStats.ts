import type { MatchStat, MatchStatType } from './api/types'

/** The home side's part of both sides' figures, in percent; null if both are zero and there is nothing to divide. */
export function homeShare({ home, away }: Pick<MatchStat, 'home' | 'away'>): number | null {
  const total = home + away
  return total > 0 ? (home / total) * 100 : null
}

const summaryTypes: readonly MatchStatType[] = ['Possession', 'Shots', 'ShotsOnTarget']

/** The three figures that say most about a match, as far as they are known. */
export const summaryStats = (stats: MatchStat[]): MatchStat[] =>
  summaryTypes.flatMap(type => stats.find(stat => stat.type === type) ?? [])
