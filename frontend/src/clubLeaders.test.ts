import { describe, expect, it } from 'vitest'
import type { SquadPlayer } from './api/types'
import { assignRanks, rankClubLeaders } from './clubLeaders'

function player(
  id: string,
  name: string,
  season: { appearances: number; goals: number; assists: number } | null,
): SquadPlayer {
  return {
    id,
    name,
    jersey: null,
    position: 'Forward',
    age: 25,
    nationality: null,
    flagUrl: null,
    season,
  }
}

describe('assignRanks', () => {
  it('assigns tie-aware competition ranks', () => {
    const items = [10, 8, 8, 5, 5, 5, 2]
    expect(assignRanks(items, x => x).map(r => r.rank)).toEqual([1, 2, 2, 4, 4, 4, 7])
  })
})

describe('rankClubLeaders', () => {
  it('ranks scorers and assisters with tie-breakers and filters out zeroes and null seasons', () => {
    const squad: SquadPlayer[] = [
      player('1', 'No Stats', null),
      player('2', 'Zero Player', { appearances: 12, goals: 0, assists: 0 }),
      player('3', 'Alpha', { appearances: 10, goals: 5, assists: 2 }),
      player('4', 'Beta', { appearances: 8, goals: 5, assists: 2 }),
      player('5', 'Creator', { appearances: 14, goals: 5, assists: 6 }),
      player('6', 'Top Scorer', { appearances: 15, goals: 12, assists: 1 }),
      player('7', 'Second Assist', { appearances: 9, goals: 1, assists: 4 }),
    ]

    const { scorers, assisters } = rankClubLeaders(squad)

    expect(scorers.map(s => [s.rank, s.player.name, s.goals])).toEqual([
      [1, 'Top Scorer', 12],
      [2, 'Creator', 5], // same goals (5), higher assists (6)
      [2, 'Beta', 5],    // same goals (5) & assists (2), fewer appearances (8 vs 10)
      [2, 'Alpha', 5],
      [5, 'Second Assist', 1],
    ])

    expect(assisters.map(a => [a.rank, a.player.name, a.assists])).toEqual([
      [1, 'Creator', 6],
      [2, 'Second Assist', 4],
      [3, 'Beta', 2],
      [3, 'Alpha', 2],
      [5, 'Top Scorer', 1],
    ])
  })

  it('respects the limit cap', () => {
    const squad = Array.from({ length: 15 }, (_, i) =>
      player(String(i), `P${i}`, { appearances: 10, goals: 15 - i, assists: i + 1 }))

    const { scorers, assisters } = rankClubLeaders(squad, 5)
    expect(scorers).toHaveLength(5)
    expect(assisters).toHaveLength(5)
    expect(scorers[0].goals).toBe(15)
    expect(assisters[0].assists).toBe(15)
  })
})
