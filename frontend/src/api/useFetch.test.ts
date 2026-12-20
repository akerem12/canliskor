import { beforeEach, describe, expect, it, vi } from 'vitest'
import { clearFetchCache, prefetch } from './useFetch'

describe('useFetch prefetch cache', () => {
  beforeEach(() => {
    clearFetchCache()
  })

  it('deduplicates concurrent prefetch calls for the same key', async () => {
    let resolveLoad: ((value: string) => void) | undefined
    const loader = vi.fn(() => new Promise<string>(resolve => { resolveLoad = resolve }))

    prefetch('squad/tur.1/432', loader)
    prefetch('squad/tur.1/432', loader)
    expect(loader).toHaveBeenCalledTimes(1)

    resolveLoad?.('ok')
    await Promise.resolve()
    await Promise.resolve()

    // Once resolved into cache, prefetch is a no-op.
    prefetch('squad/tur.1/432', loader)
    expect(loader).toHaveBeenCalledTimes(1)
  })

  it('allows retrying a key after a failed prefetch or cache clear', async () => {
    const failing = vi.fn(() => Promise.reject(new Error('network')))
    prefetch('expected/1', failing)
    await new Promise(resolve => setTimeout(resolve, 0))
    expect(failing).toHaveBeenCalledTimes(1)

    const succeeding = vi.fn(() => Promise.resolve({ home: null, away: null }))
    prefetch('expected/1', succeeding)
    await new Promise(resolve => setTimeout(resolve, 0))
    expect(succeeding).toHaveBeenCalledTimes(1)

    clearFetchCache()
    prefetch('expected/1', succeeding)
    await new Promise(resolve => setTimeout(resolve, 0))
    expect(succeeding).toHaveBeenCalledTimes(2)
  })
})
