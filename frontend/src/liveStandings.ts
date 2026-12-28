import type { LiveStandings, LiveStandingsRow, Standings } from './api/types'

/** How a team has moved, and whether it is playing, by team id. */
export type TableMoves = ReadonlyMap<string, Pick<LiveStandingsRow, 'change' | 'isLive'>>

/** The table with the live groups in the place of the official ones; the others stay as they are. */
export function withLive(standings: Standings, live: LiveStandings): { standings: Standings; moves: TableMoves } {
  const groups = new Map(live.groups.map(group => [group.name, group.rows]))
  return {
    standings: {
      ...standings,
      groups: standings.groups.map(group => {
        const rows = groups.get(group.name)
        return rows ? { ...group, rows: rows.map(({ row }) => row) } : group
      }),
    },
    moves: new Map(live.groups.flatMap(group => group.rows.map(({ row, change, isLive }) => [row.team.id, { change, isLive }] as const))),
  }
}
