import { describe, expect, it } from 'vitest'
import { initialShowOdds } from './oddsPreference'

describe('initialShowOdds', () => {
  it('hides odds until they are switched on', () => {
    expect(initialShowOdds(null)).toBe(false)
    expect(initialShowOdds('off')).toBe(false)
    expect(initialShowOdds('nonsense')).toBe(false)
  })

  it('shows them once switched on', () => {
    expect(initialShowOdds('on')).toBe(true)
  })
})
