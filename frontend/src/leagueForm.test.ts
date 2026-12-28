import { describe, expect, it } from 'vitest'
import type { LeagueForm, TeamForm, TeamRecord } from './api/types'
import { formOf, tableOf } from './leagueForm'
import { team } from './testMatch'

const record = (wins = 0, draws = 0, losses = 0, goalsFor = 0, goalsAgainst = 0): TeamRecord =>
  ({ played: wins + draws + losses, wins, draws, losses, goalsFor, goalsAgainst })
const teamForm = (id: string, home: TeamRecord, all = record(5, 5, 5)): TeamForm =>
  ({ team: team(id, id), all, home, away: record(), lastTen: record(), lastFive: record(), cleanSheets: 0, scoreless: 0, last: [] })
const league = (...groups: TeamForm[][]): LeagueForm =>
  ({ leagueCode: 'tur.1', lastUpdatedUtc: '', groups: groups.map((teams, i) => ({ name: `Group ${i + 1}`, teams })) })

describe('a table of the matches at home', () => {
  it('is ordered by points, goal difference and goals, then as the official one', () => {
    const table = tableOf(
      league([teamForm('A', record(1, 0, 1, 3, 3)), teamForm('B', record(1, 0, 1, 5, 4)), teamForm('C', record(1, 0, 1, 4, 3)), teamForm('D', record(2, 1, 0, 4, 1)), teamForm('E', record(1, 0, 1, 3, 3))]),
      'Süper Lig', 'home')

    expect(table.leagueName).toBe('Süper Lig')
    expect(table.groups[0].rows.map(({ rank, team: { id }, points, goalDifference }) => [rank, id, points, goalDifference]))
      .toEqual([[1, 'D', 7, 3], [2, 'B', 3, 1], [3, 'C', 3, 1], [4, 'A', 3, 0], [5, 'E', 3, 0]])
    // The zones belong to the official places.
    expect(table.groups[0].rows.every(row => row.note === null)).toBe(true)
  })
})

describe('the form of a team', () => {
  it('is there once it has played a few matches, from the table it has most of them in', () => {
    const form = league([teamForm('A', record(), record(1, 1, 0)), teamForm('B', record(), record(1, 1, 1))], [teamForm('B', record(), record(4, 0, 0))])
    expect(formOf(form, 'A')).toBeNull()
    expect(formOf(form, 'B')?.all.played).toBe(4)
    expect(formOf(form, 'X')).toBeNull()
  })
})
