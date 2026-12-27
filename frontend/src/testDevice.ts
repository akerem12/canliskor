import { vi } from 'vitest'
import { resetDeviceStorage } from './deviceStorage'

/** For tests: this device's storage, empty and as if the page had just been loaded. */
export function stubDevice(works = true) {
  const stored = new Map<string, string>()
  const refuse = () => {
    throw new Error('private mode')
  }
  resetDeviceStorage()
  vi.stubGlobal('window', {
    addEventListener: () => {},
    removeEventListener: () => {},
    matchMedia: () => ({ matches: false }),
    localStorage: works
      ? {
          getItem: (key: string) => stored.get(key) ?? null,
          setItem: (key: string, value: string) => stored.set(key, value),
          removeItem: (key: string) => stored.delete(key),
        }
      : { getItem: refuse, setItem: refuse, removeItem: refuse },
  })
  return stored
}
