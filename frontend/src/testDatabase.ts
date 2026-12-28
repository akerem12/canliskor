import { vi } from 'vitest'

/** For tests: just as much of the browser's IndexedDB as the notifications of this device use, kept in memory. */
export function stubDatabase() {
  const stores = new Map<string, Map<string, unknown>>()

  const request = <T>(run: () => T) => {
    const asked = { result: undefined as T | undefined, onsuccess: null as (() => void) | null, onerror: null as (() => void) | null, onupgradeneeded: null as (() => void) | null }
    queueMicrotask(() => {
      asked.result = run()
      if (asked.onupgradeneeded && stores.size === 0) asked.onupgradeneeded()
      asked.onsuccess?.()
    })
    return asked
  }
  const objectStore = (name: string) => {
    const entries = stores.get(name)
    if (!entries) throw new Error(`no store ${name}`)
    return {
      get: (key: string) => request(() => entries.get(key)),
      getAll: () => request(() => [...entries.values()]),
      put: (value: { key: string }) => request(() => entries.set(value.key, structuredClone(value)) && value.key),
      delete: (key: string) => request(() => entries.delete(key)),
      clear: () => request(() => entries.clear()),
    }
  }
  const database = {
    createObjectStore: (name: string) => stores.set(name, new Map()),
    transaction: () => ({ objectStore }),
    close: () => {},
  }
  vi.stubGlobal('indexedDB', { open: () => request(() => database) })
  return stores
}
