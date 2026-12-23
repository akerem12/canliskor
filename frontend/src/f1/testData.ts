import type { F1Career, F1Driver, F1Race, F1RaceStatus, F1Result } from './types'

export const russell: F1Driver = { id: 'russell', givenName: 'George', familyName: 'Russell', abbreviation: 'RUS' }

export const race = (round: number, status: F1RaceStatus, more: Partial<F1Race> = {}): F1Race => ({
  round,
  raceName: 'Australian Grand Prix',
  circuit: 'Albert Park Grand Prix Circuit',
  locality: 'Melbourne',
  country: 'Australia',
  date: '2026-03-08',
  start: '2026-03-08T07:00:00+03:00',
  status,
  sessions: [],
  winners: [],
  ...more,
})

export const result = (more: Partial<F1Result> = {}): F1Result => ({
  position: 1,
  outcome: 'Classified',
  driver: russell,
  team: 'Mercedes',
  number: '63',
  grid: 1,
  laps: 58,
  lapsBehind: 0,
  points: 25,
  time: '1:23:06.801',
  reason: null,
  fastestLap: false,
  ...more,
})

export const fresh = { lastUpdatedUtc: '2026-12-24T10:00:00Z', outdated: false }

export const career: F1Career = {
  totals: {
    titles: 2, starts: 403, wins: 106, podiums: 209, poles: 105, fastestLaps: 70, points: 5301.5, sprintWins: 1,
    bestChampionshipPosition: 1, bestResult: 1, grandSlams: 6, oneTwoFinishes: null,
  },
  titleYears: [2008, 2014],
  seasons: [
    { year: 2014, position: 1, champion: true, teams: ['Mercedes'], starts: 19, wins: 11, podiums: 16, poles: 7, fastestLaps: 7, points: 384 },
    { year: 2008, position: 1, champion: true, teams: ['McLaren'], starts: 18, wins: 5, podiums: 10, poles: 7, fastestLaps: 1, points: 98 },
  ],
}
