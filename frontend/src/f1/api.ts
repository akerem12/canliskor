import { getJson } from '../api/http'
import type { F1Calendar, F1ConstructorStandings, F1DriverStandings, F1RaceResult, F1Seasons } from './types'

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
