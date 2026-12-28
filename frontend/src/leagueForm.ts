import type { LeagueForm, Standings, StandingsRow, TeamForm, TeamRecord } from './api/types'

/** A part of a team's season, and with it a table of its own. */
export type FormPart = 'home' | 'away' | 'lastFive'

export const pointsOf = ({ wins, draws }: TeamRecord) => wins * 3 + draws

/** The league's tables with only the matches of that part counted. No zones: a place in here means nothing. */
export function tableOf(form: LeagueForm, leagueName: string, part: FormPart): Standings {
  return {
    leagueCode: form.leagueCode,
    leagueName,
    lastUpdatedUtc: form.lastUpdatedUtc,
    // The sort is stable: who is level in everything stays in the order of the official table.
    groups: form.groups.map(({ name, teams }) => ({
      name,
      rows: teams
        .map(({ team, [part]: record }): Omit<StandingsRow, 'rank'> => ({
          team, ...record, goalDifference: record.goalsFor - record.goalsAgainst, points: pointsOf(record), note: null, noteColor: null,
        }))
        .sort((a, b) => b.points - a.points || b.goalDifference - a.goalDifference || b.goalsFor - a.goalsFor)
        .map((row, i) => ({ ...row, rank: i + 1 })),
    })),
  }
}

/** So few matches say nothing about how a team is doing. */
export const enoughMatches = 3

/** A team in the tables. After a group stage it may be in two: then the one of the most matches. */
export const formOf = (form: LeagueForm, teamId: string): TeamForm | null =>
  form.groups.flatMap(group => group.teams)
    .filter(({ team, all }) => team.id === teamId && all.played >= enoughMatches)
    .sort((a, b) => b.all.played - a.all.played)[0] ?? null
