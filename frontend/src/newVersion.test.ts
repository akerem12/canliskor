import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { reloadForNewVersion } from './newVersion'

const reload = vi.fn()

function stub({ onLine = true, storage = true } = {}) {
  const stored = new Map<string, string>()
  const refuse = () => { throw new Error('private mode') }
  vi.stubGlobal('navigator', { onLine })
  vi.stubGlobal('window', { location: { reload } })
  vi.stubGlobal('sessionStorage', storage
    ? { getItem: (key: string) => stored.get(key) ?? null, setItem: (key: string, value: string) => stored.set(key, value) }
    : { getItem: refuse, setItem: refuse })
}

beforeEach(() => reload.mockClear())
afterEach(() => {
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

it('reloads once, and again only much later', () => {
  vi.useFakeTimers()
  stub()
  expect([reloadForNewVersion(), reloadForNewVersion()]).toEqual([true, false])
  vi.setSystemTime(Date.now() + 61_000)
  expect(reloadForNewVersion()).toBe(true)
  expect(reload).toHaveBeenCalledTimes(2)
})

it('never without a network, nor where it could go on for ever', () => {
  stub({ onLine: false })
  expect(reloadForNewVersion()).toBe(false)
  stub({ storage: false })
  expect(reloadForNewVersion()).toBe(false)
  expect(reload).not.toHaveBeenCalled()
})
