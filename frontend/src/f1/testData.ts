import type { F1Driver, F1Race, F1RaceStatus, F1Result } from './types'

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
