import type { SquadPlayer } from './api/types'

export interface ClubLeader {
  player: SquadPlayer
  rank: number
  appearances: number
  goals: number
  assists: number
}

/**
 * Assigns competition ranks where equal primary values share the same rank (e.g. 1, 2, 2, 4).
 */
export function assignRanks<T>(items: readonly T[], valueOf: (item: T) => number): { item: T; rank: number }[] {
  const ranked: { item: T; rank: number }[] = []
  for (let i = 0; i < items.length; i++) {
    const rank = i > 0 && valueOf(items[i]) === valueOf(items[i - 1])
      ? ranked[i - 1].rank
      : i + 1
    ranked.push({ item: items[i], rank })
  }
  return ranked
}

function compareByStat(
  a: SquadPlayer,
  b: SquadPlayer,
  primary: 'goals' | 'assists',
  secondary: 'goals' | 'assists',
): number {
  const sa = a.season!
  const sb = b.season!
  if (sb[primary] !== sa[primary]) return sb[primary] - sa[primary]
  if (sb[secondary] !== sa[secondary]) return sb[secondary] - sa[secondary]
  if (sa.appearances !== sb.appearances) return sa.appearances - sb.appearances
  return a.name.localeCompare(b.name)
}

/**
 * Ranks a club's squad into Top Scorers and Top Assisters from season totals already loaded with the squad.
 */
export function rankClubLeaders(
  players: readonly SquadPlayer[],
  limit = 10,
): { scorers: ClubLeader[]; assisters: ClubLeader[] } {
  const build = (primary: 'goals' | 'assists', secondary: 'goals' | 'assists'): ClubLeader[] => {
    const sorted = players
      .filter((p): p is SquadPlayer & { season: NonNullable<SquadPlayer['season']> } => p.season !== null && p.season[primary] > 0)
      .sort((a, b) => compareByStat(a, b, primary, secondary))
      .slice(0, limit)

    return assignRanks(sorted, p => p.season[primary]).map(({ item, rank }) => ({
      player: item,
      rank,
      appearances: item.season.appearances,
      goals: item.season.goals,
      assists: item.season.assists,
    }))
  }

  return {
    scorers: build('goals', 'assists'),
    assisters: build('assists', 'goals'),
  }
}
