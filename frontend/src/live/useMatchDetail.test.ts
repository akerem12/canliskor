import { describe, expect, it } from 'vitest'
import type { MatchDetail } from '../api/types'
import { newerDetail } from './useMatchDetail'

const detail = (lastUpdatedUtc: string) => ({ lastUpdatedUtc }) as MatchDetail

describe('newerDetail', () => {
  it('takes the first detail', () => {
    const incoming = detail('2026-10-03T12:00:00Z')
    expect(newerDetail(null, incoming)).toBe(incoming)
  })

  it('takes a later detail', () => {
    const incoming = detail('2026-10-03T12:00:30.5Z')
    expect(newerDetail(detail('2026-10-03T12:00:00.1234567+00:00'), incoming)).toBe(incoming)
  })

  it('keeps the current detail when an older response arrives late', () => {
    const current = detail('2026-10-03T12:00:30Z')
    expect(newerDetail(current, detail('2026-10-03T12:00:00Z'))).toBe(current)
  })

  it('takes a detail fetched at the same moment', () => {
    const incoming = detail('2026-10-03T12:00:00Z')
    expect(newerDetail(detail('2026-10-03T12:00:00Z'), incoming)).toBe(incoming)
  })

  describe('with ratings, which have a time of their own', () => {
    const rated = (lastUpdatedUtc: string, updatedUtc: string | null) =>
      ({ lastUpdatedUtc, ratings: updatedUtc && { updatedUtc } }) as MatchDetail

    it('takes new ratings for a match where nothing else has happened', () => {
      const incoming = rated('2026-10-03T12:00:00Z', '2026-10-03T12:05:00Z')
      expect(newerDetail(rated('2026-10-03T12:00:00Z', '2026-10-03T12:00:00Z'), incoming)).toBe(incoming)
    })

    it('keeps them when an answer from before arrives late', () => {
      const current = rated('2026-10-03T12:00:00Z', '2026-10-03T12:05:00Z')
      expect(newerDetail(current, rated('2026-10-03T12:00:00Z', '2026-10-03T12:00:00Z')).ratings).toBe(current.ratings)
    })

    it('puts the newer ratings to the newer rest', () => {
      const current = rated('2026-10-03T12:00:20Z', '2026-10-03T12:00:00Z')
      const incoming = rated('2026-10-03T12:00:10Z', '2026-10-03T12:00:15Z')
      expect(newerDetail(current, incoming)).toEqual(rated('2026-10-03T12:00:20Z', '2026-10-03T12:00:15Z'))
      expect(newerDetail(incoming, current)).toEqual(rated('2026-10-03T12:00:20Z', '2026-10-03T12:00:15Z'))
    })

    it('drops them when the server has none any more', () => {
      expect(newerDetail(rated('2026-10-03T12:00:00Z', '2026-10-03T12:00:00Z'), rated('2026-10-03T12:01:00Z', null)).ratings).toBeNull()
    })
  })
})
