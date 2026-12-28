import { afterEach, describe, expect, it, vi } from 'vitest'
import { stubDevice } from '../testDevice'
import { isQuietHour, isQuietNow, parseQuietHours, quietHoursOf, QuietHoursKey } from './quietHours'

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('the quiet hours', () => {
  it('are off until somebody wants them, and then a night is suggested', () => {
    expect(parseQuietHours(null)).toEqual({ from: 1, to: 8, isOn: false })
    expect(quietHoursOf(null)).toBeNull()
  })

  it('are remembered while they are off', () => {
    expect(parseQuietHours('{"from":23,"to":7,"on":false}')).toEqual({ from: 23, to: 7, isOn: false })
    expect(quietHoursOf('{"from":23,"to":7,"on":false}')).toBeNull()
    expect(quietHoursOf('{"from":23,"to":7,"on":true}')).toEqual({ from: 23, to: 7 })
  })

  it('are off if what is stored makes no sense', () => {
    for (const stored of ['', 'x', 'null', '{}', '{"from":8,"to":8,"on":true}', '{"from":24,"to":3,"on":true}', '{"from":1.5,"to":3,"on":true}', '{"from":"1","to":3,"on":true}']) {
      expect(quietHoursOf(stored)).toBeNull()
    }
  })

  it('may go across midnight; the hour they end is no longer one of them', () => {
    const quietIn = (from: number, to: number) => Array.from({ length: 24 }, (_, hour) => hour).filter(hour => isQuietHour({ from, to }, hour))
    expect(quietIn(1, 4)).toEqual([1, 2, 3])
    expect(quietIn(22, 2)).toEqual([0, 1, 22, 23])
    expect(quietIn(23, 0)).toEqual([23])
  })

  it('go by the clock in Istanbul', () => {
    const stored = stubDevice()
    stored.set(QuietHoursKey, '{"from":1,"to":8,"on":true}')
    vi.useFakeTimers({ toFake: ['Date'], now: Date.parse('2026-12-28T21:59:00Z') })
    expect(isQuietNow()).toBe(false)
    vi.setSystemTime(Date.parse('2026-12-28T22:00:00Z'))
    expect(isQuietNow()).toBe(true)
    vi.setSystemTime(Date.parse('2026-12-29T05:00:00Z'))
    expect(isQuietNow()).toBe(false)
  })
})
