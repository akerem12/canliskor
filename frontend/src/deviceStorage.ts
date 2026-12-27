// What the site keeps on this device for somebody without an account, in the browser's localStorage. Everything goes
// through here, so that every part of the page, and the site's other tabs, see a change at once.

/** Where nothing can be stored (private browsing, a full disk): a choice then holds until the page is closed. */
const unsaved = new Map<string, string | null>()

const listeners = new Set<(key: string) => void>()

export function readDevice(key: string): string | null {
  const held = unsaved.get(key)
  if (held !== undefined) return held
  try {
    return window.localStorage.getItem(key)
  } catch {
    return null
  }
}

/**
 * @param value Null removes it.
 * @returns False if it only holds until the page is closed.
 */
export function writeDevice(key: string, value: string | null): boolean {
  try {
    if (value === null) window.localStorage.removeItem(key)
    else window.localStorage.setItem(key, value)
    unsaved.delete(key)
  } catch {
    unsaved.set(key, value)
  }
  for (const listener of listeners) listener(key)
  return !unsaved.has(key)
}

/**
 * Calls back when this key changes, here or in another tab.
 * @returns A function that stops listening.
 */
export function onDeviceChange(key: string, listener: () => void): () => void {
  const here = (changed: string) => {
    if (changed === key) listener()
  }
  // No key: another tab cleared everything.
  const elsewhere = (event: StorageEvent) => {
    if (event.key === null || event.key === key) listener()
  }
  listeners.add(here)
  window.addEventListener('storage', elsewhere)
  return () => {
    listeners.delete(here)
    window.removeEventListener('storage', elsewhere)
  }
}

/** For tests: as if the page had just been loaded. */
export function resetDeviceStorage() {
  unsaved.clear()
  listeners.clear()
}
