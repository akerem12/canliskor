import { describe, expect, it } from 'vitest'
import { homeShare } from './matchStats'

describe('match statistics', () => {
  it('share a bar out between both sides', () => {
    expect(homeShare({ home: 58, away: 42 })).toBeCloseTo(58)
    expect(homeShare({ home: 0, away: 3 })).toBe(0)
  })

  it('share nothing out where there is nothing', () => {
    expect(homeShare({ home: 0, away: 0 })).toBeNull()
  })
})
