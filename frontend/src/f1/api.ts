import { getJson } from '../api/http'
import type {
  F1Calendar, F1ConstructorStandings, F1DriverProfile, F1DriverStandings, F1Pictures, F1RaceResult, F1Seasons, F1TeamProfile,
} from './types'

/** Every season since 1950, newest first. */
export const getF1Seasons = (signal?: AbortSignal) => getJson<F1Seasons>('/api/f1/seasons', signal)
/** A season's races, with the winners of those already run. */
export const getF1Calendar = (season: number, signal?: AbortSignal) =>
  getJson<F1Calendar>(`/api/f1/seasons/${season}/races`, signal)
export const getF1Race = (season: number, round: number, signal?: AbortSignal) =>
  getJson<F1RaceResult>(`/api/f1/seasons/${season}/races/${round}`, signal)
/** Only for a race with a sprint among its sessions. */
export const getF1Sprint = (season: number, round: number, signal?: AbortSignal) =>
  getJson<F1RaceResult>(`/api/f1/seasons/${season}/races/${round}/sprint`, signal)
export const getF1DriverStandings = (season: number, signal?: AbortSignal) =>
  getJson<F1DriverStandings>(`/api/f1/seasons/${season}/standings/drivers`, signal)
export const getF1ConstructorStandings = (season: number, signal?: AbortSignal) =>
  getJson<F1ConstructorStandings>(`/api/f1/seasons/${season}/standings/constructors`, signal)
/** Pictures for a season's standings, which are shown without waiting for them. */
export const getF1Pictures = (season: number, of: 'drivers' | 'constructors', signal?: AbortSignal) =>
  getJson<F1Pictures>(`/api/f1/seasons/${season}/pictures/${of}`, signal)
export const getF1Driver = (id: string, signal?: AbortSignal) =>
  getJson<F1DriverProfile>(`/api/f1/drivers/${encodeURIComponent(id)}`, signal)
export const getF1Team = (id: string, signal?: AbortSignal) =>
  getJson<F1TeamProfile>(`/api/f1/constructors/${encodeURIComponent(id)}`, signal)
