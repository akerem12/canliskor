import { beforeEach, describe, expect, it, vi } from 'vitest'
import { clearFetchCache, join, leave, prefetch } from './useFetch'

const soon = () => new Promise(resolve => setTimeout(resolve, 0))

describe('a request several parts of the page share', () => {
  beforeEach(clearFetchCache)

  function slow() {
    const signals: AbortSignal[] = []
    const load = (signal: AbortSignal) => {
      signals.push(signal)
      return new Promise<string>((_, reject) => signal.addEventListener('abort', () => reject(new DOMException('', 'AbortError'))))
    }
    return { signals, load }
  }

  it('goes on as long as anybody waits for it, and is given up after that', async () => {
    const { signals, load } = slow()
    const [first, second] = [join('standings/tur.1', load), join('standings/tur.1', load)]
    first.promise.catch(() => {})
    expect(signals).toHaveLength(1)

    leave('standings/tur.1', first)
    await soon()
    expect(signals[0].aborted).toBe(false)
    leave('standings/tur.1', second)
    await soon()
    expect(signals[0].aborted).toBe(true)

    // Whoever comes later gets a request of their own.
    join('standings/tur.1', load).promise.catch(() => {})
    expect(signals).toHaveLength(2)
  })

  it('survives the change from one page to another that wants the same', async () => {
    const { signals, load } = slow()
    leave('team/1', join('team/1', load))
    join('team/1', load)
    await soon()
    expect([signals.length, signals[0].aborted]).toEqual([1, false])
  })

  it('is not given up if it was asked for in advance', async () => {
    const { signals, load } = slow()
    prefetch('squad/1', load)
    leave('squad/1', join('squad/1', load))
    await soon()
    expect(signals[0].aborted).toBe(false)
  })
})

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
