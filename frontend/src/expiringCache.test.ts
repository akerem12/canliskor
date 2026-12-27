import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ExpiringCache } from './expiringCache'

describe('ExpiringCache', () => {
  beforeEach(() => void vi.useFakeTimers())
  afterEach(() => void vi.useRealTimers())

  it('forgets a thing after its time, also in memory', () => {
    const cache = new ExpiringCache<number>(10, 1_000)
    cache.set('a', 1)
    cache.set('b', 2)
    expect(cache.get('a')).toBe(1)

    vi.advanceTimersByTime(1_000)
    expect(cache.get('a')).toBeUndefined()
    expect(cache.size).toBe(1)

    // Never asked for again, and still gone as soon as something else comes in.
    cache.set('c', 3)
    expect(cache.size).toBe(1)
  })

  it('never holds more than it may; what was put in longest ago goes first', () => {
    const cache = new ExpiringCache<number>(3, 60_000)
    for (const [i, key] of ['a', 'b', 'c'].entries()) cache.set(key, i)
    cache.set('a', 10)
    cache.set('d', 4)

    expect(cache.size).toBe(3)
    expect([cache.get('a'), cache.get('b'), cache.get('c'), cache.get('d')]).toEqual([10, undefined, 2, 4])
  })

  it('can be emptied', () => {
    const cache = new ExpiringCache<number>(3, 60_000)
    cache.set('a', 1)
    cache.set('b', 1)
    cache.delete('a')
    expect(cache.size).toBe(1)
    cache.clear()
    expect(cache.size).toBe(0)
  })
})
