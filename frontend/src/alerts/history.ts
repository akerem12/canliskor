// The notifications this device has shown, for whoever swiped one away. They stay on the device: public/sw.js notes down
// what it shows in the browser's database, and here they are read. Whoever changes the one changes the other.
//
// In the Android app the phone shows them itself while the app is closed, without telling it. So the app only knows
// those that came while it was open, were tapped, or are still among the phone's notifications when it is opened.

const Database = 'canliskor'
const Store = 'notifications'
/** Says to every open page of the site that there is news. */
const Channel = 'canliskor.notifications'

const MaxKept = 50
const KeepMs = 7 * 24 * 60 * 60_000

export interface PastNotification {
  /** The notification's tag: one that took another's place on the screen takes it here, too. */
  key: string
  title: string
  body: string
  /** The page it leads to, e.g. "/?league=tur.1&match=1"; null if that isn't known. */
  url: string | null
  /** Milliseconds since 1970. */
  at: number
}

const isPast = (value: unknown): value is PastNotification => {
  const { key, title, body, url, at } = (value ?? {}) as Record<string, unknown>
  return typeof key === 'string' && typeof title === 'string' && typeof body === 'string' && (url === null || typeof url === 'string') && typeof at === 'number'
}

/** What is worth showing of what is stored, the latest first. */
export const latestFirst = (stored: unknown[], now: number): PastNotification[] =>
  stored.filter(isPast).filter(({ at }) => now - at < KeepMs).sort((a, b) => b.at - a.at).slice(0, MaxKept)

const answer = <T>(request: IDBRequest<T>) => new Promise<T>((resolve, reject) => {
  request.onsuccess = () => resolve(request.result)
  request.onerror = () => reject(request.error)
})

async function withStore<T>(mode: IDBTransactionMode, run: (store: IDBObjectStore) => Promise<T>): Promise<T> {
  const opening = indexedDB.open(Database, 1)
  opening.onupgradeneeded = () => opening.result.createObjectStore(Store, { keyPath: 'key' })
  const database = await answer(opening)
  try {
    return await run(database.transaction(Store, mode).objectStore(Store))
  } finally {
    database.close()
  }
}

export const readHistory = () => withStore('readonly', async store => latestFirst(await answer(store.getAll()), Date.now()))

/** Where nothing can be stored there is no history; the notification itself matters more. */
export async function remember(shown: Omit<PastNotification, 'at'>) {
  try {
    await withStore('readwrite', async store => {
      const known: unknown = await answer(store.get(shown.key))
      // Seen again among the phone's notifications: it is as old as it was.
      const isSame = isPast(known) && known.title === shown.title && known.body === shown.body
      await answer(store.put({ ...shown, url: shown.url ?? (isSame ? known.url : null), at: isSame ? known.at : Date.now() }))
      const all = await answer(store.getAll()) as { key: string }[]
      const kept = new Set(latestFirst(all, Date.now()).map(({ key }) => key))
      for (const { key } of all) if (!kept.has(key)) store.delete(key)
    })
    announce()
  } catch {
    // Private browsing, a full disk.
  }
}

export async function clearHistory() {
  try {
    await withStore('readwrite', store => answer(store.clear()))
    announce()
  } catch {
    // Then there is nothing stored either.
  }
}

function announce() {
  if (typeof BroadcastChannel === 'undefined') return
  const channel = new BroadcastChannel(Channel)
  channel.postMessage(null)
  channel.close()
}

/**
 * Calls back when there may be something new.
 * @returns A function that stops listening.
 */
export function onHistoryChange(listener: () => void): () => void {
  const whenShown = () => {
    if (document.visibilityState === 'visible') listener()
  }
  document.addEventListener('visibilitychange', whenShown)
  const channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel(Channel)
  if (channel) channel.onmessage = listener
  return () => {
    document.removeEventListener('visibilitychange', whenShown)
    channel?.close()
  }
}
