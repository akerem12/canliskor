import { describe, expect, it } from 'vitest'
import { homeShare, summaryStats } from './matchStats'

describe('match statistics', () => {
  it('share a bar out between both sides', () => {
    expect(homeShare({ home: 58, away: 42 })).toBeCloseTo(58)
    expect(homeShare({ home: 0, away: 3 })).toBe(0)
  })

  it('share nothing out where there is nothing', () => {
    expect(homeShare({ home: 0, away: 0 })).toBeNull()
  })

  it('sum up with possession, shots and shots on target, as far as they are known', () => {
    const stats = [{ type: 'Fouls', home: 3, away: 4 }, { type: 'ShotsOnTarget', home: 1, away: 0 }, { type: 'Possession', home: 50, away: 50 }] as const
    expect(summaryStats([...stats]).map(stat => stat.type)).toEqual(['Possession', 'ShotsOnTarget'])
    expect(summaryStats([])).toEqual([])
  })
})
