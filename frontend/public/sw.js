// The site's service worker. Its only job is notifications: the server pushes one (a kick-off reminder, line-ups
// announced, a goal), the browser wakes this file even when the site is closed, and it shows the notification and opens the
// match when it is tapped. It caches nothing, so it can never serve an old version of the site.

self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()))

// The payload is written by the server (backend WebPushSender): { title, body, url, tag, icon }. The icon is the crest
// of the team the notification is about; Safari on the iPhone ignores it and always shows the site's own icon.
self.addEventListener('push', event => {
  let data = {}
  try {
    data = event.data ? event.data.json() : {}
  } catch {
    // Not ours or damaged: a plain notification is still better than the browser's "updated in the background".
  }

  const shown = self.registration.showNotification(data.title || 'CanlıSkor', {
    body: data.body || '',
    // The same tag replaces the earlier notification instead of adding a second one.
    tag: data.tag,
    icon: data.icon || '/icon-192.png',
    data: { url: data.url || '/' },
  })
  // Noting it down may fail (private browsing, a full disk); showing it must not suffer from that.
  event.waitUntil(Promise.all([shown, data.title ? remember(data).catch(() => {}) : undefined]))
})

// What was shown, for the page to list. The page's side is src/alerts/history.ts: the names, the shape and how much is
// kept are the same there.
const MaxKept = 50
const KeepMs = 7 * 24 * 60 * 60 * 1000

const answer = request => new Promise((resolve, reject) => {
  request.onsuccess = () => resolve(request.result)
  request.onerror = () => reject(request.error)
})

async function remember({ title, body, url, tag }) {
  const opening = indexedDB.open('canliskor', 1)
  opening.onupgradeneeded = () => opening.result.createObjectStore('notifications', { keyPath: 'key' })
  const database = await answer(opening)
  try {
    const store = database.transaction('notifications', 'readwrite').objectStore('notifications')
    const at = Date.now()
    await answer(store.put({ key: tag || `${at}`, title, body: body || '', url: url || null, at }))
    const all = await answer(store.getAll())
    all.sort((a, b) => b.at - a.at)
    all.forEach((entry, i) => {
      if (i >= MaxKept || at - entry.at > KeepMs) store.delete(entry.key)
    })
  } finally {
    database.close()
  }
  const channel = new BroadcastChannel('canliskor.notifications')
  channel.postMessage(null)
  channel.close()
}

self.addEventListener('notificationclick', event => {
  event.notification.close()
  // Only navigate to same-origin paths: ignore any external or malformed URL in a push payload.
  let url = self.location.origin + '/'
  try {
    const parsed = new URL(event.notification.data?.url || '/', self.location.origin)
    if (parsed.origin === self.location.origin) url = parsed.href
  } catch {
    // Malformed URL falls back to the home page.
  }

  event.waitUntil(
    (async () => {
      // A tab of the site that is already open is brought to the front and sent to the match; else a new one opens.
      const tabs = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
      for (const tab of tabs) {
        try {
          if (tab.url !== url && typeof tab.navigate === 'function') {
            await tab.navigate(url)
          }
          await tab.focus()
          return
        } catch {
          // A tab this worker doesn't control can't be navigated: try the next one.
        }
      }
      await self.clients.openWindow(url)
    })(),
  )
})
