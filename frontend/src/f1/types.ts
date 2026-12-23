// Mirrors backend/src/CanliSkor.Api/Contracts/Formula1Responses.cs.

/** On every answer. */
export interface F1Freshness {
  lastUpdatedUtc: string
  /** The last known data, served because the source couldn't be reached. */
  outdated: boolean
}

export interface F1Seasons extends F1Freshness {
  /** Years, newest first. */
  seasons: number[]
}

export type F1RaceStatus = 'Upcoming' | 'InProgress' | 'Finished'
export type F1SessionType = 'Practice1' | 'Practice2' | 'Practice3' | 'SprintQualifying' | 'Sprint' | 'Qualifying'

export interface F1Driver {
  id: string
  givenName: string
  familyName: string
  /** e.g. "VER"; null for drivers of the past. */
  abbreviation: string | null
}

export interface F1Session {
  type: F1SessionType
  /** YYYY-MM-DD. */
  date: string
  /** Istanbul time with offset; null if only the day is known. */
  start: string | null
}

export interface F1Race {
  round: number
  raceName: string
  circuit: string
  locality: string | null
  country: string | null
  /** YYYY-MM-DD. */
  date: string
  /** Istanbul time with offset; null for races before 2005. */
  start: string | null
  status: F1RaceStatus
  sessions: F1Session[]
  /** Usually one; two when they shared a car (1950s). Empty until the result is known. */
  winners: { driver: F1Driver; team: string | null }[]
}

export interface F1Calendar extends F1Freshness {
  season: number
  races: F1Race[]
}

export type F1Outcome =
  | 'Classified' | 'Retired' | 'Disqualified' | 'Excluded' | 'Withdrawn' | 'DidNotQualify' | 'DidNotStart'

export interface F1Result {
  position: number
  outcome: F1Outcome
  driver: F1Driver
  team: string | null
  number: string | null
  grid: number | null
  laps: number | null
  lapsBehind: number | null
  points: number
  /** The winner's race time, or the gap to it; null for lapped and retired drivers. */
  time: string | null
  /** Why a driver stopped, in the source's words; null if unknown. */
  reason: string | null
  fastestLap: boolean
}

export interface F1RaceResult extends F1Freshness {
  season: number
  race: F1Race
  /** Empty until the result is known. */
  results: F1Result[]
}

export interface F1DriverStandings extends F1Freshness {
  season: number
  rows: { position: number | null; driver: F1Driver; teams: string[]; points: number; wins: number }[]
}

export interface F1ConstructorStandings extends F1Freshness {
  season: number
  /** None before 1958, when this championship began. */
  rows: { position: number | null; id: string; team: string; points: number; wins: number }[]
}

export interface F1Image {
  url: string
  /** The one for a dark page, if that is another. */
  darkUrl: string | null
  /** Names the picture's author and licence. */
  pageUrl: string | null
}

/** By driver or constructor id, best first; those without a picture are left out. */
export interface F1Pictures extends F1Freshness {
  pictures: Record<string, F1Image[]>
}

export interface F1Career {
  totals: {
    titles: number
    /** Races started; a constructor's count once, however many cars it entered. */
    starts: number
    wins: number
    podiums: number
    poles: number
    fastestLaps: number
    points: number
    sprintWins: number
    bestChampionshipPosition: number | null
    bestResult: number | null
    /** Pole, win, fastest lap and every lap led; null for a constructor. */
    grandSlams: number | null
    /** Null for a driver. */
    oneTwoFinishes: number | null
  }
  titleYears: number[]
  /** Newest first. */
  seasons: {
    year: number
    position: number | null
    champion: boolean
    /** Whom a driver drove for; empty for a constructor. */
    teams: string[]
    starts: number
    wins: number
    podiums: number
    poles: number
    fastestLaps: number
    points: number
  }[]
}

export interface F1Profile extends F1Freshness {
  /** Two letters, "GB". */
  countryCode: string | null
  /** Best first: the first that can be loaded is the one to show. */
  pictures: F1Image[]
  career: F1Career | null
  /** True if the statistics couldn't be loaded; without them and false: there are none. */
  careerMissing: boolean
}

export interface F1DriverProfile extends F1Profile {
  driver: F1Driver
  /** YYYY-MM-DD. */
  born: string | null
  died: string | null
}

export interface F1TeamProfile extends F1Profile {
  id: string
  team: string
}
